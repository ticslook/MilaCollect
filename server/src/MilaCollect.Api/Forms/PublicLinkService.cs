using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Api.Storage;
using MilaCollect.Models;
using MilaCollect.Shared;

namespace MilaCollect.Api.Forms;

/// <summary>Pesquisa aberta pelo link público, com a situação do link.</summary>
public sealed record PublicFormView(PublicLink Link, Form Form, FormDefinition Definition, string DefinitionJson, int Count, string? ClosedReason)
{
    public bool IsOpen => ClosedReason is null;
}

/// <summary>Configuração do link pelo dono/editor.</summary>
public sealed record LinkSettings(bool IsOpen, DateOnly? ClosesOn, int? MaxResponses, string? FinalMessage);

/// <summary>
/// Responder por link (/r/{slug}): configuração pelo dono/editor e recebimento das respostas anônimas, com as
/// mesmas regras de visibilidade e validação do app (FormDefinition do projeto Shared).
/// </summary>
public sealed class PublicLinkService(FormService forms, IMediaStorage storage, Dashboard.DashboardNotifier? notifier = null)
{
    public const long MaxPhotoBytes = 15L * 1024 * 1024;
    /// <summary>Corpo máximo do envio das respostas (JSON). Uma entrevista normal tem poucos KB.</summary>
    public const long MaxSubmitBytes = 512 * 1024;
    /// <summary>Caracteres por resposta (texto longo incluído) e no total da entrevista.</summary>
    public const int MaxAnswerChars = 10_000;
    public const int MaxTotalChars = 200_000;
    public const int MinElapsedMs = 3000;
    public static readonly TimeSpan UploadWindow = TimeSpan.FromHours(2);

    private AppDbContext Db => forms.Db;

    public static string Url(string baseUrl, string slug) => $"{baseUrl.TrimEnd('/')}/r/{slug}";

    // ===================== Configuração =====================

    public async Task<PublicLink?> GetAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (_, role) = await forms.AccessAsync(formId, userId, ct: ct);
        if (!FormService.CanEdit(role)) throw FormException.Forbidden("Só o dono e os editores configuram o link.");
        return await Db.PublicLinks.FirstOrDefaultAsync(l => l.FormId == formId, ct);
    }

    public async Task<PublicLink> SaveAsync(Guid formId, Guid userId, LinkSettings settings, CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, ct: ct);
        if (!FormService.CanEdit(role)) throw FormException.Forbidden("Só o dono e os editores configuram o link.");
        if (settings.MaxResponses is int max && (max < 1 || max > 1_000_000))
            throw new FormException("limite_invalido", "O limite de respostas deve ser um número a partir de 1.");
        if (await forms.CurrentVersionAsync(formId, ct) is null)
            throw new FormException("sem_questionario", "Publique o questionário pelo app antes de abrir o link.");

        var link = await Db.PublicLinks.FirstOrDefaultAsync(l => l.FormId == formId, ct);
        if (link is null)
        {
            link = new PublicLink { FormId = formId, Slug = await NewSlugAsync(form.Title, ct) };
            Db.PublicLinks.Add(link);
        }
        link.IsOpen = settings.IsOpen;
        // Encerra no fim do dia escolhido (horário de Brasília/Rondônia).
        link.ClosesAt = settings.ClosesOn is DateOnly d
            ? TimeZoneInfo.ConvertTimeToUtc(d.AddDays(1).ToDateTime(TimeOnly.MinValue), ResponseService.Zone)
            : null;
        link.MaxResponses = settings.MaxResponses;
        link.FinalMessage = FormService.Trim(settings.FinalMessage, 2000);
        await Db.SaveChangesAsync(ct);
        return link;
    }

    public static DateOnly? ClosesOn(PublicLink link) =>
        link.ClosesAt is DateTime c ? DateOnly.FromDateTime(ResponseService.ToLocal(c).AddDays(-1)) : null;

    public Task<int> CountAsync(Guid formId, CancellationToken ct = default) =>
        Db.Responses.CountAsync(r => r.FormId == formId && r.Source == ResponseSource.Link, ct);

    // ===================== Página pública =====================

    /// <summary>null = link inexistente (ou pesquisa sem questionário).</summary>
    public async Task<PublicFormView?> LoadAsync(string slug, CancellationToken ct = default)
    {
        var link = await Db.PublicLinks.Include(l => l.Form).FirstOrDefaultAsync(l => l.Slug == slug, ct);
        if (link?.Form is null) return null;
        var version = await forms.CurrentVersionAsync(link.FormId, ct);
        var def = version is null ? null : FormService.ParseDefinition(version.DefinitionJson);
        if (def is null) return null;
        var count = await CountAsync(link.FormId, ct);
        return new PublicFormView(link, link.Form, def, JsonSerializer.Serialize(def, FormJson.Options), count, ClosedReason(link, count));
    }

    public static string? ClosedReason(PublicLink link, int count)
    {
        if (!link.IsOpen) return "Esta pesquisa não está recebendo respostas no momento.";
        if (link.ClosesAt is DateTime c && c <= DateTime.UtcNow) return "O prazo para responder a esta pesquisa terminou.";
        if (link.MaxResponses is int max && count >= max) return "Esta pesquisa já recebeu o número máximo de respostas.";
        return null;
    }

    /// <summary>Valida e grava a resposta do navegador. Devolve as fotos que ainda devem ser enviadas.</summary>
    public async Task<PublicSubmitResult> SubmitAsync(string slug, PublicSubmitRequest req, CancellationToken ct = default)
    {
        // Isca preenchida ou envio rápido demais = robô. Responde como se tivesse dado certo, sem gravar.
        var view = await LoadAsync(slug, ct) ?? throw FormException.NotFound("Link não encontrado.");
        if (!string.IsNullOrEmpty(req.Website) || req.ElapsedMs < MinElapsedMs)
            return new PublicSubmitResult(req.ResponseUid, new(), view.Link.FinalMessage);
        if (view.ClosedReason is { } closed) throw new FormException("link_fechado", closed, StatusCodes.Status409Conflict);
        if (req.ResponseUid == Guid.Empty) throw new FormException("resposta_invalida", "Resposta sem identificador.");

        var existing = await Db.Responses.AnyAsync(r => r.ResponseUid == req.ResponseUid, ct);
        if (existing) return new PublicSubmitResult(req.ResponseUid, new(), view.Link.FinalMessage); // reenvio (clique duplo)

        var def = view.Definition;
        var answers = Clean(def, req.Answers ?? new());
        var problems = Validate(def, answers, req.Refused);
        if (problems.Count > 0)
            throw new FormException("respostas_invalidas", "Confira as respostas: " + string.Join(" ", problems.Take(3)));

        var response = new Response
        {
            ResponseUid = req.ResponseUid,
            FormId = view.Form.Id,
            FormVersion = Math.Max(1, def.Version),
            Source = ResponseSource.Link,
            RespondentName = "",
            DeviceName = "link",
            Refused = req.Refused,
            AnswersJson = JsonSerializer.Serialize(answers),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        Db.Responses.Add(response);

        var pending = new List<string>();
        foreach (var file in MediaValue.ReferencedFiles(def, answers))
        {
            var name = IMediaStorage.SafeFileName(file);
            if (name != file || pending.Contains(name)) continue;
            var media = new MediaFile
            {
                ResponseId = response.Id,
                FileName = name,
                ObjectKey = IMediaStorage.KeyFor(view.Form.Id, response.ResponseUid, name),
                ContentType = "image/jpeg"
            };
            Db.MediaFiles.Add(media);
            pending.Add(name);
        }
        await Db.SaveChangesAsync(ct);
        notifier?.Notify(view.Form.Id); // painéis abertos recalculam
        return new PublicSubmitResult(response.ResponseUid, pending, view.Link.FinalMessage);
    }

    /// <summary>
    /// Confere, antes de ler o arquivo, se a foto é esperada: resposta do link desta pesquisa, enviada há menos de 2 h,
    /// arquivo ainda não recebido, tipo JPEG/PNG e tamanho declarado dentro do limite.
    /// </summary>
    public async Task<MediaFile> PrepareUploadAsync(string slug, Guid responseUid, string fileName, long length, string contentType,
        CancellationToken ct = default)
    {
        if (length <= 0 || length > MaxPhotoBytes)
            throw new FormException("arquivo_grande", $"A foto deve ter até {MaxPhotoBytes / (1024 * 1024)} MB.");
        if (contentType is not ("image/jpeg" or "image/png"))
            throw new FormException("tipo_invalido", "Envie uma foto (JPEG ou PNG).");
        var media = await Db.MediaFiles.Include(m => m.Response)
            .FirstOrDefaultAsync(m => m.Response!.ResponseUid == responseUid && m.FileName == fileName, ct);
        var link = await Db.PublicLinks.FirstOrDefaultAsync(l => l.Slug == slug, ct);
        if (media?.Response is null || link is null || media.Response.FormId != link.FormId || media.Response.Source != ResponseSource.Link
            || media.UploadedAt is not null || media.Response.CreatedAt < DateTime.UtcNow - UploadWindow)
            throw FormException.NotFound("Arquivo não esperado.");
        if (!storage.IsConfigured)
            throw new FormException("armazenamento", "O envio de fotos não está disponível agora.", StatusCodes.Status503ServiceUnavailable);
        return media;
    }

    /// <summary>Foto de uma resposta do link (já conferida por PrepareUploadAsync), uma vez por arquivo.</summary>
    public async Task UploadAsync(MediaFile media, MemoryStream content, string contentType, CancellationToken ct = default)
    {
        if (!LooksLike(content, contentType))
            throw new FormException("tipo_invalido", "O arquivo enviado não é uma foto JPEG ou PNG.");
        content.Position = 0;
        await storage.UploadAsync(media.ObjectKey, content, contentType, ct);
        media.UploadedAt = DateTime.UtcNow;
        media.SizeBytes = content.Length;
        media.ContentType = contentType;
        await Db.SaveChangesAsync(ct);
        if (media.Response is not null) notifier?.Notify(media.Response.FormId);
    }

    /// <summary>Assinatura do arquivo (primeiros bytes) confere com o tipo declarado?</summary>
    public static bool LooksLike(MemoryStream content, string contentType)
    {
        var b = content.GetBuffer();
        var n = content.Length;
        return contentType switch
        {
            "image/jpeg" => n >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF,
            "image/png" => n >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47
                           && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A,
            _ => false
        };
    }

    // ===================== Validação (mesmas regras do app) =====================

    /// <summary>
    /// Só as chaves que a pesquisa conhece (perguntas, "Outro", data do termo, localização da entrevista), com tamanho
    /// limitado. Chaves desconhecidas são descartadas: antes, qualquer coisa enviada ia parar no banco.
    /// </summary>
    public static Dictionary<string, string> Clean(FormDefinition def, Dictionary<string, string> answers)
    {
        var allowed = AllowedKeys(def);
        var clean = new Dictionary<string, string>();
        long total = 0;
        foreach (var (rawKey, rawValue) in answers)
        {
            var key = rawKey?.Trim();
            if (string.IsNullOrEmpty(key) || rawValue is null || !allowed.Contains(key)) continue;
            var value = rawValue.Trim();
            if (value.Length > MaxAnswerChars)
                throw new FormException("resposta_grande", $"Uma das respostas passa de {MaxAnswerChars:N0} caracteres.");
            total += key.Length + value.Length;
            if (total > MaxTotalChars)
                throw new FormException("resposta_grande", "As respostas são grandes demais para enviar.");
            clean[key] = value;
        }
        return clean;
    }

    /// <summary>Chaves que o navegador pode mandar para esta pesquisa.</summary>
    public static HashSet<string> AllowedKeys(FormDefinition def)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { FormDefinition.InterviewLocationKey };
        foreach (var q in def.AllQuestions())
        {
            if (string.IsNullOrWhiteSpace(q.Id)) continue;
            keys.Add(q.Id);
            keys.Add(q.OtherKey);
            keys.Add(q.ConsentAtKey);
        }
        return keys;
    }

    /// <summary>Perguntas visíveis obrigatórias respondidas e respostas válidas. Áudio não é exigido no navegador.</summary>
    public static List<string> Validate(FormDefinition def, Dictionary<string, string> answers, bool refused)
    {
        var problems = new List<string>();
        var numbers = def.QuestionNumbers();
        foreach (var q in def.AllQuestions())
        {
            if (!q.IsVisible(answers)) continue;
            answers.TryGetValue(q.Id, out var value);
            var name = numbers.TryGetValue(q.Id, out var n) ? $"Pergunta {n}" : $"\"{Short(q.Text)}\"";
            if (refused)
            {
                // Recusa: só o termo precisa estar respondido (com "nao").
                if (q.Type == QuestionType.Consent && value == "nao") return problems;
                if (q.Type == QuestionType.Consent) { problems.Add($"{name}: termo sem resposta."); return problems; }
                continue;
            }
            if (q.Type == QuestionType.Consent && value == "nao" && !q.ContinueOnRefusal)
            {
                problems.Add($"{name}: para continuar é preciso concordar com o termo.");
                continue;
            }
            if (q.Required && q.Type != QuestionType.Audio && !q.IsAnswered(value))
            {
                problems.Add($"{name} é obrigatória.");
                continue;
            }
            if (q.ValidateAnswer(value) is { } error) problems.Add($"{name}: {error}");
            if (q.Type == QuestionType.Photo && MediaValue.Photos(value).Count > q.EffectiveMaxPhotos)
                problems.Add($"{name}: no máximo {q.EffectiveMaxPhotos} fotos.");
        }
        if (refused) problems.Add("Recusa sem termo de consentimento.");
        return problems;
    }

    private static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;

    private async Task<string> NewSlugAsync(string title, CancellationToken ct)
    {
        var baseSlug = Slug.Make(title, 30, '-');
        if (string.IsNullOrEmpty(baseSlug)) baseSlug = "pesquisa";
        for (int attempt = 0; ; attempt++)
        {
            var suffix = FormService.RandomCode().Replace("-", "")[..5].ToLowerInvariant();
            var slug = $"{baseSlug}-{suffix}";
            if (attempt >= 5 || !await Db.PublicLinks.AnyAsync(l => l.Slug == slug, ct)) return slug;
        }
    }
}
