using System.Net.Http.Json;
using System.Text.Json;
using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>
/// Versão nova das pesquisas baixadas do servidor (equipe ou pública): quando o dono ou um editor publica, quem aplica
/// fica sabendo antes de usar o questionário antigo. Consulta leve (POST /api/forms/versions, só números), com tempo curto:
/// sem internet, sem login ou com o servidor lento, segue sem avisar e sem travar.
/// Pesquisas criadas no aparelho, importadas, embutidas e cópias de "Duplicar" não entram (não são "Baixada").
/// Rascunhos continuam na versão em que começaram; cada resposta guarda a sua.
/// </summary>
public static class FormUpdates
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record VersionsRequest(List<Guid> Ids);
    private sealed record VersionInfo(Guid Id, int Version);

    /// <summary>Id local → versão publicada no servidor (só as mais novas que a do aparelho).</summary>
    private static readonly Dictionary<string, int> _available = new();
    private static DateTime _lastCheck = DateTime.MinValue;
    private static readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Mudou a lista de pesquisas com versão nova.</summary>
    public static event EventHandler? Changed;

    public static int? AvailableVersion(string localId)
    {
        lock (_available) return _available.TryGetValue(localId, out var v) ? v : null;
    }

    private static bool Checkable(LocalForm f) =>
        f.Origin == FormOrigin.Downloaded && !f.IsArchived && Guid.TryParse(f.ServerId, out _);

    /// <summary>
    /// Consulta as pesquisas baixadas (ou só <paramref name="only"/>). <paramref name="minInterval"/> evita repetir a consulta
    /// a cada troca de aba. Devolve false se não conseguiu falar com o servidor.
    /// </summary>
    public static async Task<bool> CheckAsync(string? only = null, TimeSpan? timeout = null, TimeSpan? minInterval = null)
    {
        if (!ApiConfig.IsConfigured || !AuthService.Instance.IsSignedIn
            || Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return false;
        if (only is null && minInterval is { } min && DateTime.UtcNow - _lastCheck < min) return true;

        await FormRepository.Instance.EnsureLoadedAsync();
        var forms = FormRepository.Instance.GetAll().Where(Checkable).Where(f => only is null || f.Id == only).ToList();
        if (forms.Count == 0) return true;

        if (!await _gate.WaitAsync(0)) return true; // já tem uma consulta em andamento
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(3));
            var ids = forms.Select(f => Guid.Parse(f.ServerId!)).ToList();
            using var response = await AuthService.Instance.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, AuthService.Url("/api/forms/versions"))
            {
                Content = JsonContent.Create(new VersionsRequest(ids), options: Json)
            }, cts.Token);
            if (!response.IsSuccessStatusCode) return false;
            var versions = await response.Content.ReadFromJsonAsync<List<VersionInfo>>(Json, cts.Token) ?? new();
            var byServer = versions.ToDictionary(v => v.Id, v => v.Version);

            bool changed = false;
            lock (_available)
            {
                foreach (var f in forms)
                {
                    // Sem acesso (privada sem equipe) ou sem versão: não oferece atualização.
                    int? server = byServer.TryGetValue(Guid.Parse(f.ServerId!), out var v) ? v : null;
                    if (server is int s && s > f.Version)
                    {
                        if (!_available.TryGetValue(f.Id, out var old) || old != s) { _available[f.Id] = s; changed = true; }
                    }
                    else if (_available.Remove(f.Id)) changed = true;
                }
            }
            if (only is null) _lastCheck = DateTime.UtcNow;
            if (changed) Changed?.Invoke(null, EventArgs.Empty);
            return true;
        }
        catch
        {
            return false; // offline, servidor dormindo ou lento: segue sem avisar
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Baixa a versão nova e atualiza a pesquisa no lugar (mesmo id; respostas mantidas).</summary>
    public static async Task<bool> DownloadAsync(string localId, CancellationToken ct = default)
    {
        var local = FormRepository.Instance.Get(localId);
        if (local is null || !Guid.TryParse(local.ServerId, out var sid)) return false;
        var download = await ServerFormsService.GetAsync(sid, ct);
        var (_, _, updated) = await ServerFormsService.SaveAsync(download);
        lock (_available) _available.Remove(localId);
        Changed?.Invoke(null, EventArgs.Empty);
        return updated;
    }

    public static async Task<int> DraftCountAsync(string localId) =>
        (await DatabaseService.Instance.GetResponsesForFormAsync(localId)).Count(r => r.IsDraft);

    /// <summary>No Wi-Fi com a sincronização automática ligada: baixa sozinho as versões novas (sem perguntar).</summary>
    public static async Task<int> AutoUpdateAsync()
    {
        if (!SyncService.AutoSyncOnWifi || !SyncService.OnWifi) return 0;
        if (!await CheckAsync(timeout: TimeSpan.FromSeconds(10))) return 0;
        List<string> pending;
        lock (_available) pending = _available.Keys.ToList();
        int done = 0;
        foreach (var id in pending)
        {
            // Com questionário em andamento, quem decide é a pessoa (ao abrir a pesquisa): não troca a versão no meio.
            if (await DraftCountAsync(id) > 0) continue;
            try { if (await DownloadAsync(id)) done++; }
            catch { /* tenta de novo na próxima abertura */ }
        }
        return done;
    }
}
