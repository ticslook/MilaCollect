using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Api.Storage;
using Microsoft.Extensions.Options;
using MilaCollect.Shared;

namespace MilaCollect.Api.Sync;

/// <summary>
/// Sincronização do app: recebe respostas finalizadas em lotes (idempotente por ResponseUid) e devolve URLs
/// pré-assinadas para o app enviar fotos e áudios direto ao Backblaze B2.
/// </summary>
public static class SyncEndpoints
{
    public const int MaxResponsesPerBatch = 50;
    public const long MaxMediaBytes = 100L * 1024 * 1024;   // 100 MB por arquivo (1 h de áudio do app ≈ 30 MB)
    public const int MaxDefinitionChars = 8 * 1024 * 1024;

    public static void MapSyncEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/sync").RequireAuthorization(ApiSetup.ApiPolicy);
        api.MapPost("", SyncAsync).RequireRateLimiting(ApiSetup.AccountRateLimit);
        api.MapPost("/media/confirm", ConfirmMediaAsync);
        api.MapGet("/responses", ListAsync);
    }

    private static IResult Error(string code, string message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ApiError(code, message), statusCode: status);

    // ===================== POST /api/sync =====================

    private static async Task<IResult> SyncAsync(SyncRequest body, ClaimsPrincipal principal, FormService forms,
        IMediaStorage storage, ILoggerFactory logs, IOptions<LimitsOptions> limitOptions, Dashboard.DashboardNotifier notifier,
        HttpContext http, CancellationToken ct)
    {
        var limits = limitOptions.Value;
        var db = forms.Db;
        var me = await AuthEndpoints.FindUserAsync(principal, db, ct);
        if (me is null) return Results.Unauthorized();
        // Versão do app (administração → Aplicativo). Salva junto com as respostas.
        Admin.AppVersions.Record(me, http, Admin.AppVersions.SemVersao, substituir: false);
        var appVersion = Admin.AppVersions.FromRequest(http);

        var clientFormId = (body.FormId ?? "").Trim();
        if (clientFormId.Length is 0 or > 100) return Error("pesquisa_invalida", "Identificador da pesquisa inválido.");
        var responses = body.Responses ?? new();
        if (responses.Count > MaxResponsesPerBatch)
            return Error("lote_grande", $"Envie no máximo {MaxResponsesPerBatch} respostas por vez.");
        if (body.Definition is { Length: > MaxDefinitionChars })
            return Error("questionario_grande", "O questionário é grande demais para enviar.");
        if (body.Definition is { Length: > 0 } && !IsJson(body.Definition))
            return Error("questionario_invalido", "O questionário enviado não é um JSON válido.");

        // A pesquisa: a baixada do servidor (se é da equipe), a da conta com o mesmo id ou uma cópia nova nesta conta.
        Form form; FormRole? role; bool created;
        try { (form, role, created) = await forms.ResolveAsync(me, clientFormId, body.ServerFormId, body.Title, body.FormVersion, ct); }
        catch (FormException ex) { return FormEndpoints.Error(ex); }
        if (created && string.IsNullOrEmpty(body.Definition))
            return Error("questionario_ausente", "Envie o questionário junto na primeira sincronização desta pesquisa.");

        // Versão do questionário: quem edita (dono/editor) registra; entrevistador só envia respostas.
        if (!string.IsNullOrEmpty(body.Definition) && FormService.CanEdit(role) && body.FormVersion >= form.CurrentVersion)
            await forms.SaveVersionAsync(form, me.Id, Math.Max(1, body.FormVersion), body.SchemaVersion, body.Definition,
                FormService.ParseDefinition(body.Definition), ct, body.Title);

        // Pesquisa de outra pessoa (equipe ou pública): respostas que antes caíram numa cópia automática na conta de quem
        // envia voltam para a original (regra antiga; ver StrayCopies).
        if (!created && form.OwnerId != me.Id && body.ServerFormId == form.Id)
        {
            var stray = await Forms.StrayCopies.FindAsync(db, me.Id, form, ct);
            if (stray.Count > 0) await Forms.StrayCopies.ApplyAsync(db, stray, ct);
        }

        // Respostas que já existem (em qualquer pesquisa: o ResponseUid é único no servidor).
        var uids = responses.Select(r => r.ResponseUid).Where(u => u != Guid.Empty).Distinct().ToList();
        var existing = await db.Responses.Include(r => r.Media)
            .Where(r => uids.Contains(r.ResponseUid)).ToDictionaryAsync(r => r.ResponseUid, ct);
        // Papel da pessoa em cada pesquisa de que participa (para saber se pode mexer em resposta de outra pessoa).
        var myRoles = await db.FormMembers.Where(m => m.UserId == me.Id).ToDictionaryAsync(m => m.FormId, m => m.Role, ct);

        // Cota de mídia do dono da pesquisa (fotos e áudios somados em todas as pesquisas dele).
        var ownerId = form.OwnerId;
        long mediaUsed = await db.MediaFiles.Where(m => m.Response!.Form!.OwnerId == ownerId).SumAsync(m => (long?)m.SizeBytes, ct) ?? 0;

        var results = new List<SyncResponseResult>();
        var removedKeys = new List<string>();
        var pendingUploads = new List<(SyncResponseResult Result, Response Entity)>();
        var seen = new HashSet<Guid>();

        foreach (var item in responses)
        {
            if (item.ResponseUid == Guid.Empty || !seen.Add(item.ResponseUid))
            {
                results.Add(Fail(item.ResponseUid, "Resposta sem identificador ou repetida no lote."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(item.AnswersJson) || !IsJson(item.AnswersJson))
            {
                results.Add(Fail(item.ResponseUid, "Respostas em formato inválido."));
                continue;
            }
            if (item.AnswersJson.Length > limits.MaxAnswersJsonChars)
            {
                results.Add(Fail(item.ResponseUid, "As respostas desta entrevista são grandes demais para enviar."));
                continue;
            }
            var media = (item.Media ?? new())
                .Select(m => m with { FileName = IMediaStorage.SafeFileName(m.FileName) })
                .GroupBy(m => m.FileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (media.FirstOrDefault(m => m.SizeBytes < 0 || m.SizeBytes > MaxMediaBytes) is { } big)
            {
                results.Add(Fail(item.ResponseUid,
                    $"O arquivo {big.FileName} passa de {MaxMediaBytes / (1024 * 1024)} MB e não pode ser enviado."));
                continue;
            }

            string status;
            existing.TryGetValue(item.ResponseUid, out var entity);
            if (entity is not null && entity.SubmittedById != me.Id
                && !(myRoles.TryGetValue(entity.FormId, out var entityRole) && FormService.CanEdit(entityRole)))
            {
                // Já está no servidor, enviada por outra pessoa (ex.: veio por transferência de aparelho). Só quem enviou,
                // ou dono/editor da pesquisa dela, pode atualizar; um entrevistador não sobrescreve a de um colega.
                results.Add(new SyncResponseResult(item.ResponseUid, "outra_conta",
                    "Esta resposta já foi enviada por outra conta.", true, new()));
                continue;
            }

            // Cota de mídia: soma o que esta resposta acrescenta (arquivos novos ou maiores).
            long extra = 0;
            foreach (var m in media)
            {
                var current = entity?.Media.FirstOrDefault(x => string.Equals(x.FileName, m.FileName, StringComparison.OrdinalIgnoreCase));
                extra += Math.Max(0, m.SizeBytes - (current?.SizeBytes ?? 0));
            }
            if (extra > 0 && mediaUsed + extra > limits.MediaBytesPerAccount)
            {
                results.Add(Fail(item.ResponseUid,
                    $"O espaço para fotos e áudios desta pesquisa ({limits.MediaMegabytesPerAccount:N0} MB por conta) acabou."));
                continue;
            }
            mediaUsed += extra;

            if (entity is null)
            {
                entity = new Response
                {
                    ResponseUid = item.ResponseUid,
                    FormId = form.Id,
                    SubmittedById = me.Id,
                    Source = ResponseSource.App
                };
                db.Responses.Add(entity);
                Apply(entity, item);
                entity.AppVersion = appVersion;
                status = "criada";
            }
            else if (Utc(item.UpdatedAt) > entity.UpdatedAt)
            {
                Apply(entity, item);
                entity.ReceivedAt = DateTime.UtcNow;
                entity.AppVersion = appVersion;
                status = "atualizada";
            }
            else
            {
                status = "igual";
            }

            // Mídia: só muda junto com os dados (resposta nova ou mais recente).
            if (status != "igual")
            {
                var wanted = media.ToDictionary(m => m.FileName, StringComparer.OrdinalIgnoreCase);
                foreach (var old in entity.Media.Where(m => !wanted.ContainsKey(m.FileName)).ToList())
                {
                    removedKeys.Add(old.ObjectKey);
                    entity.Media.Remove(old);
                    db.MediaFiles.Remove(old);
                }
                foreach (var m in media)
                {
                    var file = entity.Media.FirstOrDefault(x => string.Equals(x.FileName, m.FileName, StringComparison.OrdinalIgnoreCase));
                    var contentType = ContentTypeFor(m.FileName, m.ContentType);
                    if (file is null)
                    {
                        file = new MediaFile
                        {
                            ResponseId = entity.Id,
                            FileName = m.FileName,
                            ObjectKey = IMediaStorage.KeyFor(entity.FormId, entity.ResponseUid, m.FileName),
                            ContentType = contentType,
                            SizeBytes = m.SizeBytes
                        };
                        entity.Media.Add(file);
                        db.MediaFiles.Add(file); // explícito: chave Guid já preenchida
                    }
                    else if (file.SizeBytes != m.SizeBytes)
                    {
                        // Arquivo trocado (mesmo nome, outro tamanho): precisa subir de novo.
                        file.SizeBytes = m.SizeBytes;
                        file.ContentType = contentType;
                        file.UploadedAt = null;
                    }
                }
            }

            var result = new SyncResponseResult(item.ResponseUid, status, null, false, new());
            results.Add(result);
            pendingUploads.Add((result, entity));
        }

        await db.SaveChangesAsync(ct);
        notifier.Notify(form.Id); // painéis abertos recalculam

        // URLs de envio para o que ainda não subiu.
        var needsStorage = pendingUploads.Any(p => p.Entity.Media.Any(m => m.UploadedAt is null));
        if (needsStorage && !storage.IsConfigured)
            return Error("armazenamento", "O envio de fotos e áudios não está disponível no servidor agora. Tente mais tarde.",
                StatusCodes.Status503ServiceUnavailable);

        for (int i = 0; i < results.Count; i++)
        {
            var match = pendingUploads.FirstOrDefault(p => ReferenceEquals(p.Result, results[i]));
            if (match.Entity is null) continue;
            var uploads = match.Entity.Media.Where(m => m.UploadedAt is null)
                .Select(m => new SyncUpload(m.FileName, storage.GetUploadUrl(m.ObjectKey, m.ContentType), m.ContentType))
                .ToList();
            results[i] = results[i] with { Uploads = uploads, Complete = uploads.Count == 0 };
        }

        if (removedKeys.Count > 0 && storage.IsConfigured)
        {
            try { await storage.DeleteAsync(removedKeys, ct); }
            catch (Exception ex) { logs.CreateLogger("Sync").LogWarning(ex, "Falha ao apagar {Count} arquivos substituídos", removedKeys.Count); }
        }

        return Results.Ok(new SyncResult(form.Id, form.Code, results));
    }

    // ===================== POST /api/sync/media/confirm =====================

    private static async Task<IResult> ConfirmMediaAsync(MediaConfirmRequest body, ClaimsPrincipal principal, AppDbContext db,
        IMediaStorage storage, Dashboard.DashboardNotifier notifier, CancellationToken ct)
    {
        var me = await AuthEndpoints.FindUserAsync(principal, db, ct);
        if (me is null) return Results.Unauthorized();

        var response = await db.Responses.Include(r => r.Media)
            .FirstOrDefaultAsync(r => r.ResponseUid == body.ResponseUid, ct);
        if (response is null || response.SubmittedById != me.Id
            && !await db.FormMembers.AnyAsync(m => m.UserId == me.Id && m.FormId == response.FormId && m.Role != FormRole.Interviewer, ct))
            return Error("resposta_nao_encontrada", "Resposta não encontrada no servidor.", StatusCodes.Status404NotFound);

        var names = new HashSet<string>((body.FileNames ?? new()).Select(IMediaStorage.SafeFileName), StringComparer.OrdinalIgnoreCase);
        var toCheck = response.Media.Where(m => m.UploadedAt is null && names.Contains(m.FileName)).ToList();
        if (toCheck.Count > 0 && !storage.IsConfigured)
            return Error("armazenamento", "O envio de fotos e áudios não está disponível no servidor agora. Tente mais tarde.",
                StatusCodes.Status503ServiceUnavailable);

        var rejected = new List<string>();
        foreach (var m in toCheck)
        {
            // Uma URL pré-assinada não limita o tamanho do envio: confere o arquivo que chegou de fato.
            var size = await storage.GetSizeAsync(m.ObjectKey, ct);
            if (size is null) continue;
            if (size.Value > MaxMediaBytes || (m.SizeBytes > 0 && size.Value > m.SizeBytes))
            {
                rejected.Add(m.ObjectKey);
                continue;
            }
            m.SizeBytes = size.Value;
            m.UploadedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        if (toCheck.Any(m => m.UploadedAt is not null)) notifier.Notify(response.FormId); // miniaturas novas no painel
        if (rejected.Count > 0)
        {
            try { await storage.DeleteAsync(rejected, ct); } catch { /* fica como pendente; o app tenta enviar de novo */ }
        }

        var missing = response.Media.Where(m => m.UploadedAt is null).Select(m => m.FileName).ToList();
        return Results.Ok(new MediaConfirmResult(response.ResponseUid, missing.Count == 0, missing));
    }

    // ===================== GET /api/sync/responses =====================

    private static async Task<IResult> ListAsync(ClaimsPrincipal principal, AppDbContext db, string? formId, CancellationToken ct)
    {
        var me = await AuthEndpoints.FindUserAsync(principal, db, ct);
        if (me is null) return Results.Unauthorized();

        var query = db.Responses.Where(r => r.SubmittedById == me.Id);
        if (!string.IsNullOrWhiteSpace(formId)) query = query.Where(r => r.Form!.ClientFormId == formId);
        var list = await query.OrderByDescending(r => r.ReceivedAt).Take(500)
            .Select(r => new ServerResponseSummary(r.ResponseUid, r.Form!.ClientFormId, r.Form.Title, r.FormVersion, r.DeviceName,
                r.Refused, r.CreatedAt, r.UpdatedAt, r.ReceivedAt, r.Media.Count, r.Media.Count(m => m.UploadedAt != null)))
            .ToListAsync(ct);
        return Results.Ok(list);
    }

    // ===================== Auxiliares =====================

    private static void Apply(Response entity, SyncResponseItem item)
    {
        entity.FormVersion = Math.Max(1, item.FormVersion);
        entity.RespondentName = Trim(item.RespondentName, 200) ?? "";
        entity.DeviceId = Trim(item.DeviceId, 64);
        entity.DeviceName = Trim(item.DeviceName, 100);
        entity.Refused = item.Refused;
        entity.AnswersJson = item.AnswersJson;
        entity.CreatedAt = Utc(item.CreatedAt);
        entity.UpdatedAt = Utc(item.UpdatedAt);
    }

    private static SyncResponseResult Fail(Guid uid, string message) => new(uid, "erro", message, false, new());

    private static DateTime Utc(DateTime d) => d.Kind switch
    {
        DateTimeKind.Utc => d,
        DateTimeKind.Local => d.ToUniversalTime(),
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc)
    };

    private static string? Trim(string? s, int max)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > max ? s[..max] : s;
    }

    private static bool IsJson(string s)
    {
        try { using var _ = JsonDocument.Parse(s); return true; }
        catch (JsonException) { return false; }
    }

    internal static string ContentTypeFor(string fileName, string? declared) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".m4a" or ".mp4" => "audio/mp4",
        // Outras extensões não usam o tipo informado pelo app (poderia ser text/html): o arquivo só baixa.
        _ => "application/octet-stream"
    };
}
