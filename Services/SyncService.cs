using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>Falha que impede a sincronização inteira (sem login, sem internet, servidor fora do ar).</summary>
public class SyncException(string message, bool needsLogin = false) : Exception(message)
{
    public bool NeedsLogin { get; } = needsLogin;
}

/// <summary>Resultado de uma rodada de sincronização.</summary>
public sealed class SyncSummary
{
    public int Pending { get; set; }
    public int Synced { get; set; }
    public int Failed => Pending - Synced;
    public List<string> Errors { get; } = new();
    public bool Interrupted { get; set; }

    internal void AddError(string message)
    {
        if (!Errors.Contains(message)) Errors.Add(message);
    }
}

/// <summary>
/// Envia ao servidor as respostas finalizadas (e recusas) ainda não sincronizadas, pesquisa por pesquisa, em lotes.
/// Fotos e áudios vão direto ao armazenamento (URL pré-assinada); a resposta só fica "Sincronizada" quando
/// o servidor confirma que toda a mídia chegou. Reenviar não duplica (ResponseUid); nada local é apagado.
/// </summary>
public static class SyncService
{
    private const int BatchSize = 20;
    private const string AutoSyncKey = "sync_auto_wifi";

    private static readonly SemaphoreSlim Running = new(1, 1);
    private static readonly HttpClient UploadHttp = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool IsRunning => Running.CurrentCount == 0;

    /// <summary>Sincronizar sozinho ao abrir o app quando estiver no Wi-Fi (padrão: sim).</summary>
    public static bool AutoSyncOnWifi
    {
        get => Preferences.Default.Get(AutoSyncKey, true);
        set => Preferences.Default.Set(AutoSyncKey, value);
    }

    public static async Task<int> CountPendingAsync() =>
        (await DatabaseService.Instance.GetAllResponsesAsync()).Count(IsPending);

    public static bool IsPending(SavedResponse r) => !r.IsDraft && r.SyncedAt is null;

    public static bool OnWifi => Connectivity.Current.NetworkAccess == NetworkAccess.Internet
        && Connectivity.Current.ConnectionProfiles.Contains(ConnectionProfile.WiFi);

    /// <summary>Roda uma sincronização. null = já havia outra em andamento.</summary>
    /// <param name="only">Filtro opcional: só as respostas pendentes que passarem (uma resposta, uma pesquisa).</param>
    public static async Task<SyncSummary?> RunAsync(IProgress<string>? progress = null, CancellationToken ct = default,
        Func<SavedResponse, bool>? only = null)
    {
        if (!await Running.WaitAsync(0, ct)) return null;
        try
        {
            return await RunCoreAsync(progress, only, ct);
        }
        finally
        {
            Running.Release();
            _ = FormUpdates.CheckAsync(timeout: TimeSpan.FromSeconds(6)); // depois de sincronizar: alguma pesquisa mudou?
        }
    }

    private static async Task<SyncSummary> RunCoreAsync(IProgress<string>? progress, Func<SavedResponse, bool>? only, CancellationToken ct)
    {
        var auth = AuthService.Instance;
        if (!ApiConfig.IsConfigured)
            throw new SyncException("O servidor do MilaCollect ainda não está configurado neste app.");
        if (!auth.IsSignedIn)
            throw new SyncException("Entre com sua conta Google para enviar as respostas ao servidor.", needsLogin: true);
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            throw new SyncException("Sem conexão com a internet. As respostas continuam salvas no aparelho; tente de novo quando tiver sinal.");

        var all = await DatabaseService.Instance.GetAllResponsesAsync();
        var pending = all.Where(r => IsPending(r) && (only is null || only(r))).OrderBy(r => r.CreatedAt).ToList();
        var summary = new SyncSummary { Pending = pending.Count };
        if (pending.Count == 0) return summary;

        await WakeServerAsync(progress, ct);

        if (await auth.GetAccessTokenAsync(ct: ct) is null)
            throw auth.IsSignedIn
                ? new SyncException("Não foi possível renovar a sua sessão agora. Tente de novo em instantes.")
                : new SyncException("Sua sessão expirou. Entre de novo com a conta Google para sincronizar.", needsLogin: true);

        await FormRepository.Instance.EnsureLoadedAsync();
        int done = 0;
        try
        {
            foreach (var group in pending.GroupBy(r => r.FormId))
            {
                var def = await FormRepository.Instance.GetDefinitionAsync(group.Key);
                var items = group.ToList();
                if (def is null)
                {
                    summary.AddError($"{Plural(items.Count, "resposta", "respostas")} de uma pesquisa removida do aparelho não " +
                                     (items.Count == 1 ? "pôde" : "puderam") + " ser enviada(s).");
                    done += items.Count;
                    continue;
                }

                var definition = FormFileService.Serialize(def);
                var serverId = Guid.TryParse(FormRepository.Instance.Get(group.Key)?.ServerId, out var sid) ? sid : (Guid?)null;
                bool first = true;
                foreach (var batch in items.Chunk(BatchSize))
                {
                    progress?.Report($"Enviando respostas: {done + 1} a {done + batch.Length} de {pending.Count}…");
                    summary.Synced += await SendBatchAsync(def, serverId, first ? definition : null, batch, summary, progress, ct);
                    done += batch.Length;
                    first = false;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            summary.Interrupted = true;
            summary.AddError("A conexão com o servidor caiu no meio do envio. O que já foi enviado está salvo; toque em Sincronizar de novo para continuar.");
        }
        return summary;
    }

    /// <summary>O servidor gratuito dorme sem uso: a primeira chamada pode levar até ~1 minuto.</summary>
    internal static async Task WakeServerAsync(IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Conectando ao servidor…");
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var call = AuthService.Http.GetAsync(AuthService.Url("/api/health"), ct);
                if (await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(4), ct)) != call)
                    progress?.Report("Acordando o servidor… a primeira conexão do dia pode levar até 1 minuto.");
                using var response = await call;
                if (response.IsSuccessStatusCode) return;
                if (attempt >= 2)
                    throw new SyncException($"O servidor respondeu com erro ({(int)response.StatusCode}). Tente de novo mais tarde.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (attempt >= 2)
                    throw new SyncException("Não foi possível falar com o servidor. Confira a internet e tente de novo em alguns minutos.");
            }
            progress?.Report("Acordando o servidor… mais um instante.");
        }
    }

    /// <summary>Envia um lote; devolve quantas respostas ficaram sincronizadas.</summary>
    private static async Task<int> SendBatchAsync(FormDefinition def, Guid? serverId, string? definition, SavedResponse[] batch,
        SyncSummary summary, IProgress<string>? progress, CancellationToken ct)
    {
        var local = new Dictionary<Guid, (SavedResponse Response, Dictionary<string, string> Files)>();
        var items = new List<SyncResponseItem>();
        foreach (var r in batch)
        {
            if (!Guid.TryParse(r.ResponseUid, out var uid))
            {
                r.ResponseUid = null; // ganha um id novo ao salvar
                await DatabaseService.Instance.SaveResponseAsync(r);
                uid = Guid.Parse(r.ResponseUid!);
            }
            var answers = ParseAnswers(r.AnswersJson);
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in MediaValue.ReferencedFiles(def, answers))
            {
                var path = Path.Combine(MediaService.Root, r.Id.ToString(), name);
                if (File.Exists(path)) files[name] = path;
            }
            local[uid] = (r, files);
            items.Add(new SyncResponseItem(uid, r.EffectiveFormVersion, r.RespondentName, r.DeviceId, r.DeviceName, r.Refused,
                r.AnswersJson, ToUtc(r.CreatedAt), ToUtc(r.UpdatedAt ?? r.CreatedAt),
                files.Select(f => new SyncMediaItem(f.Key, ContentTypeFor(f.Key), new FileInfo(f.Value).Length)).ToList()));
        }

        var request = new SyncRequest(def.Id, serverId, Math.Max(1, def.Version), def.SchemaVersion, def.Title, definition, items);
        using var response = await AuthService.Instance.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, AuthService.Url("/api/sync"))
        {
            Content = JsonContent.Create(request, options: Json)
        }, ct);

        if (!response.IsSuccessStatusCode)
        {
            var message = await ErrorMessageAsync(response, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new SyncException("Sua sessão expirou. Entre de novo com a conta Google para sincronizar.", needsLogin: true);
            summary.AddError(message);
            return 0;
        }

        var result = await response.Content.ReadFromJsonAsync<SyncResult>(Json, ct)
                     ?? throw new HttpRequestException("Resposta vazia do servidor.");
        // Lembra em qual pesquisa do servidor as respostas entraram (a da equipe ou a da conta).
        if (serverId != result.ServerFormId)
            await FormRepository.Instance.SetServerInfoAsync(def.Id, result.ServerFormId.ToString(), null, null);
        int synced = 0;
        int totalUploads = result.Responses.Sum(r => r.Uploads?.Count ?? 0), sent = 0;
        foreach (var item in result.Responses)
        {
            if (!local.TryGetValue(item.ResponseUid, out var entry)) continue;
            if (item.Status == "erro")
            {
                summary.AddError(item.Mensagem ?? "O servidor recusou uma resposta.");
                continue;
            }

            bool complete = item.Complete;
            if (!complete && item.Uploads is { Count: > 0 })
            {
                var uploaded = new List<string>();
                foreach (var up in item.Uploads)
                {
                    sent++;
                    progress?.Report($"Enviando fotos e áudios: {sent} de {totalUploads}…");
                    if (!entry.Files.TryGetValue(up.FileName, out var path) || !File.Exists(path))
                    {
                        summary.AddError($"O arquivo {up.FileName} não foi encontrado no aparelho.");
                        continue;
                    }
                    if (await UploadAsync(up, path, ct)) uploaded.Add(up.FileName);
                    else summary.AddError("Algumas fotos ou áudios não subiram. Toque em Sincronizar de novo para tentar outra vez.");
                }
                complete = await ConfirmAsync(item.ResponseUid, uploaded, ct);
            }

            if (complete && await DatabaseService.Instance.MarkSyncedAsync(entry.Response.Id, entry.Response.UpdatedAt))
                synced++;
        }
        return synced;
    }

    private static async Task<bool> UploadAsync(SyncUpload up, string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(up.ContentType);
        using var request = new HttpRequestMessage(HttpMethod.Put, up.Url) { Content = content };
        using var response = await UploadHttp.SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    private static async Task<bool> ConfirmAsync(Guid uid, List<string> files, CancellationToken ct)
    {
        using var response = await AuthService.Instance.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, AuthService.Url("/api/sync/media/confirm"))
        {
            Content = JsonContent.Create(new MediaConfirmRequest(uid, files), options: Json)
        }, ct);
        if (!response.IsSuccessStatusCode) return false;
        var result = await response.Content.ReadFromJsonAsync<MediaConfirmResult>(Json, ct);
        return result?.Complete == true;
    }

    internal static async Task<string> ErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ApiErrorBody>(Json, ct);
            if (!string.IsNullOrWhiteSpace(error?.Mensagem)) return error.Mensagem;
        }
        catch { }
        return $"O servidor respondeu com erro ({(int)response.StatusCode}). Tente de novo mais tarde.";
    }

    private static Dictionary<string, string> ParseAnswers(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(); }
        catch { return new(); }
    }

    /// <summary>As datas do app são horário local (o SQLite devolve sem fuso).</summary>
    private static DateTime ToUtc(DateTime d) => d.Kind == DateTimeKind.Utc ? d : DateTime.SpecifyKind(d, DateTimeKind.Local).ToUniversalTime();

    private static string ContentTypeFor(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".m4a" => "audio/mp4",
        _ => "application/octet-stream"
    };

    private static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    // Contratos da API (iguais aos de server/src/MilaCollect.Shared/ApiContracts.cs; JSON camelCase).
    private sealed record SyncRequest(string FormId, Guid? ServerFormId, int FormVersion, int SchemaVersion, string? Title, string? Definition,
        List<SyncResponseItem> Responses);
    private sealed record SyncResponseItem(Guid ResponseUid, int FormVersion, string? RespondentName, string? DeviceId,
        string? DeviceName, bool Refused, string AnswersJson, DateTime CreatedAt, DateTime UpdatedAt, List<SyncMediaItem>? Media);
    private sealed record SyncMediaItem(string FileName, string? ContentType, long SizeBytes);
    private sealed record SyncUpload(string FileName, string Url, string ContentType);
    private sealed record SyncResponseResult(Guid ResponseUid, string Status, string? Mensagem, bool Complete, List<SyncUpload>? Uploads);
    private sealed record SyncResult(Guid ServerFormId, string FormCode, List<SyncResponseResult> Responses);
    private sealed record MediaConfirmRequest(Guid ResponseUid, List<string> FileNames);
    private sealed record MediaConfirmResult(Guid ResponseUid, bool Complete, List<string>? Missing);
    private sealed record ApiErrorBody(string? Erro, string? Mensagem);
}
