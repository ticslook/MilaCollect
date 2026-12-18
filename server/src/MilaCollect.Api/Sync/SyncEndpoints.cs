using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Storage;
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
        api.MapPost("", SyncAsync);
        api.MapPost("/media/confirm", ConfirmMediaAsync);
        api.MapGet("/responses", ListAsync);
    }

    private static IResult Error(string code, string message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ApiError(code, message), statusCode: status);

    // ===================== POST /api/sync =====================

    private static async Task<IResult> SyncAsync(SyncRequest body, ClaimsPrincipal principal, AppDbContext db,
        IMediaStorage storage, ILoggerFactory logs, CancellationToken ct)
    {
        var me = await AuthEndpoints.FindUserAsync(principal, db, ct);
        if (me is null) return Results.Unauthorized();

        var clientFormId = (body.FormId ?? "").Trim();
        if (clientFormId.Length is 0 or > 100) return Error("pesquisa_invalida", "Identificador da pesquisa inválido.");
        var responses = body.Responses ?? new();
        if (responses.Count > MaxResponsesPerBatch)
            return Error("lote_grande", $"Envie no máximo {MaxResponsesPerBatch} respostas por vez.");
        if (body.Definition is { Length: > MaxDefinitionChars })
            return Error("questionario_grande", "O questionário é grande demais para enviar.");
        if (body.Definition is { Length: > 0 } && !IsJson(body.Definition))
            return Error("questionario_invalido", "O questionário enviado não é um JSON válido.");

        // A pesquisa da conta: a que a pessoa criou ou da qual participa. Se só existe na conta de outra
        // pessoa (ex.: a mesma pesquisa embutida ou um arquivo compartilhado), vira uma cópia separada nesta conta.
        var form = await db.Forms.FirstOrDefaultAsync(f => f.OwnerId == me.Id && f.ClientFormId == clientFormId, ct);
        var role = FormRole.Owner;
        if (form is null)
        {
            var member = await db.FormMembers.Include(m => m.Form)
                .Where(m => m.UserId == me.Id && m.Form!.ClientFormId == clientFormId)
                .OrderBy(m => m.Role).FirstOrDefaultAsync(ct);
            if (member is not null) { form = member.Form; role = member.Role; }
        }

        if (form is null)
        {
            if (string.IsNullOrEmpty(body.Definition))
                return Error("questionario_ausente", "Envie o questionário junto na primeira sincronização desta pesquisa.");
            form = new Form
            {
                ClientFormId = clientFormId,
                OwnerId = me.Id,
                Title = Trim(body.Title, 300) is { Length: > 0 } t ? t : "Pesquisa sem título",
                CurrentVersion = Math.Max(1, body.FormVersion),
                Code = await NewCodeAsync(db, ct)
            };
            form.Members.Add(new FormMember { UserId = me.Id, Role = FormRole.Owner });
            db.Forms.Add(form);
        }

        // Versão do questionário: quem edita (dono/editor) registra a versão nova; entrevistador só envia respostas.
        if (!string.IsNullOrEmpty(body.Definition) && role != FormRole.Interviewer && body.FormVersion >= 1)
        {
            var version = Math.Max(1, body.FormVersion);
            var exists = db.Entry(form).State != EntityState.Added
                && await db.FormVersions.AnyAsync(v => v.FormId == form.Id && v.Version == version, ct);
            if (!exists)
            {
                db.FormVersions.Add(new FormVersion
                {
                    FormId = form.Id,
                    Version = version,
                    SchemaVersion = body.SchemaVersion,
                    DefinitionJson = body.Definition,
                    CreatedById = me.Id
                });
            }
            if (version >= form.CurrentVersion)
            {
                form.CurrentVersion = version;
                if (Trim(body.Title, 300) is { Length: > 0 } title) form.Title = title;
            }
            form.UpdatedAt = DateTime.UtcNow;
        }

        // Respostas que já existem (em qualquer pesquisa: o ResponseUid é único no servidor).
        var uids = responses.Select(r => r.ResponseUid).Where(u => u != Guid.Empty).Distinct().ToList();
        var existing = await db.Responses.Include(r => r.Media)
            .Where(r => uids.Contains(r.ResponseUid)).ToDictionaryAsync(r => r.ResponseUid, ct);
        var accessibleForms = await db.FormMembers.Where(m => m.UserId == me.Id).Select(m => m.FormId).ToListAsync(ct);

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
            var media = (item.Media ?? new())
                .Select(m => m with { FileName = IMediaStorage.SafeFileName(m.FileName) })
                .GroupBy(m => m.FileName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (media.FirstOrDefault(m => m.SizeBytes > MaxMediaBytes) is { } big)
            {
                results.Add(Fail(item.ResponseUid,
                    $"O arquivo {big.FileName} passa de {MaxMediaBytes / (1024 * 1024)} MB e não pode ser enviado."));
                continue;
            }

            string status;
            existing.TryGetValue(item.ResponseUid, out var entity);
            if (entity is not null && entity.FormId != form.Id
                && !accessibleForms.Contains(entity.FormId) && entity.SubmittedById != me.Id)
            {
                // Já está no servidor, numa pesquisa de outra pessoa (ex.: veio por transferência de aparelho).
                results.Add(new SyncResponseResult(item.ResponseUid, "outra_conta",
                    "Esta resposta já foi enviada por outra conta.", true, new()));
                continue;
            }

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
                status = "criada";
            }
            else if (Utc(item.UpdatedAt) > entity.UpdatedAt)
            {
                Apply(entity, item);
                entity.ReceivedAt = DateTime.UtcNow;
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
        IMediaStorage storage, CancellationToken ct)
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

        foreach (var m in toCheck)
            if (await storage.ExistsAsync(m.ObjectKey, ct))
                m.UploadedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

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
        _ => string.IsNullOrWhiteSpace(declared) || declared.Length > 100 ? "application/octet-stream" : declared
    };

    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // sem 0/O, 1/I

    /// <summary>Código curto da pesquisa (ex.: K7Q2-MXR4), único.</summary>
    private static async Task<string> NewCodeAsync(AppDbContext db, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var chars = RandomNumberGenerator.GetItems<char>(CodeAlphabet, 8);
            var code = $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
            if (attempt >= 5 || !await db.Forms.AnyAsync(f => f.Code == code, ct)) return code;
        }
    }
}
