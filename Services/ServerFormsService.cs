using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>Erro com mensagem pronta para mostrar (pt-BR).</summary>
public sealed class ServerFormsException(string message, bool needsLogin = false) : Exception(message)
{
    public bool NeedsLogin { get; } = needsLogin;
}

/// <summary>
/// Pesquisas no servidor: publicar a deste aparelho, listar as da conta/equipes e as públicas, baixar (por lista ou código)
/// e aceitar convite de equipe. Endpoints em server/src/MilaCollect.Api/Forms/FormEndpoints.cs.
/// </summary>
public static class ServerFormsService
{
    // Papéis e visibilidade chegam como texto ("Owner", "Public"...).
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public enum Role { Owner, Editor, Interviewer }
    public enum Visibility { Private, Public }

    public sealed record FormSummary(Guid Id, string ClientFormId, string Title, string? Description, Role? Role, int CurrentVersion,
        string Code, Visibility Visibility, string OwnerName, int ResponseCount, DateTime UpdatedAt);
    public sealed record FormDownload(Guid Id, string ClientFormId, string Title, int Version, Role? Role, string Code, string Definition);
    private sealed record PublishRequest(string FormId, Guid? ServerFormId, int Version, int SchemaVersion, string? Title, string Definition);
    public sealed record PublishResult(Guid ServerFormId, string Code, int Version, bool Created, Role Role);
    public sealed record AcceptInviteResult(Guid FormId, string ClientFormId, string Title, Role Role);

    public static string RoleLabel(Role? role) => role switch
    {
        Role.Owner => "Dono",
        Role.Editor => "Editor",
        Role.Interviewer => "Entrevistador",
        _ => "Pública"
    };

    public static bool CanEdit(Role? role) => role is Role.Owner or Role.Editor;

    private static async Task EnsureReadyAsync(CancellationToken ct)
    {
        if (!ApiConfig.IsConfigured)
            throw new ServerFormsException("O servidor do MilaCollect ainda não está configurado neste app.");
        if (!AuthService.Instance.IsSignedIn)
            throw new ServerFormsException("Entre com sua conta Google para usar as pesquisas do servidor.", needsLogin: true);
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            throw new ServerFormsException("Sem conexão com a internet. Tente de novo quando tiver sinal.");
        try
        {
            await SyncService.WakeServerAsync(null, ct);
        }
        catch (SyncException ex)
        {
            throw new ServerFormsException(ex.Message);
        }
    }

    private static async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        await EnsureReadyAsync(ct);
        HttpResponseMessage response;
        try
        {
            response = await AuthService.Instance.SendAsync(() =>
            {
                var request = new HttpRequestMessage(method, AuthService.Url(path));
                if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
                return request;
            }, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ServerFormsException("Não foi possível falar com o servidor. Confira a internet e tente de novo.");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new ServerFormsException("Sua sessão expirou. Entre de novo com a conta Google.", needsLogin: true);
            if (!response.IsSuccessStatusCode)
                throw new ServerFormsException(await SyncService.ErrorMessageAsync(response, ct));
            // 204 (ações sem retorno, ex. apagar): o servidor não manda corpo.
            if (response.StatusCode == HttpStatusCode.NoContent && typeof(T) == typeof(bool)) return (T)(object)true;
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
                   ?? throw new ServerFormsException("Resposta vazia do servidor.");
        }
    }

    // ===================== Consultas =====================

    /// <summary>As da conta e as das equipes de que a pessoa participa.</summary>
    public static Task<List<FormSummary>> ListMineAsync(CancellationToken ct = default) =>
        SendAsync<List<FormSummary>>(HttpMethod.Get, "/api/forms", null, ct);

    public static Task<List<FormSummary>> ListPublicAsync(string? search, CancellationToken ct = default) =>
        SendAsync<List<FormSummary>>(HttpMethod.Get, "/api/forms/public?busca=" + Uri.EscapeDataString(search ?? ""), null, ct);

    public static Task<FormDownload> GetAsync(Guid serverId, CancellationToken ct = default) =>
        SendAsync<FormDownload>(HttpMethod.Get, $"/api/forms/{serverId}", null, ct);

    public static Task<FormDownload> GetByCodeAsync(string code, CancellationToken ct = default) =>
        SendAsync<FormDownload>(HttpMethod.Get, $"/api/forms/code/{Uri.EscapeDataString(code.Trim())}", null, ct);

    public static Task<AcceptInviteResult> AcceptInviteAsync(string code, CancellationToken ct = default) =>
        SendAsync<AcceptInviteResult>(HttpMethod.Post, $"/api/invites/{Uri.EscapeDataString(InviteCode(code))}/accept", null, ct);

    /// <summary>Só o dono: manda a pesquisa para a lixeira do site (30 dias; restaura pelo site).</summary>
    public static Task<bool> MoveToTrashAsync(Guid serverId, CancellationToken ct = default) =>
        SendAsync<bool>(HttpMethod.Delete, $"/api/forms/{serverId}", null, ct);

    private sealed record WebSessionRequest(Guid FormId);
    private sealed record WebSessionResponse(string Url);

    /// <summary>Endereço de uso único (60 s) que abre o painel da pesquisa no site já logado (WebView do app).</summary>
    public static async Task<string> PanelUrlAsync(Guid serverId, CancellationToken ct = default) =>
        (await SendAsync<WebSessionResponse>(HttpMethod.Post, "/api/auth/web-session", new WebSessionRequest(serverId), ct)).Url;

    /// <summary>QR lido: link …/convite/CODIGO ou o código puro (XXXX-XXXX).</summary>
    public static bool LooksLikeInvite(string text)
    {
        var t = text.Trim();
        if (t.Contains("://")) return t.Contains("/convite/", StringComparison.OrdinalIgnoreCase);
        return System.Text.RegularExpressions.Regex.IsMatch(t, "^[A-Za-z0-9]{4}-?[A-Za-z0-9]{4}$");
    }

    /// <summary>Aceita o código puro ou o link inteiro do convite (…/convite/ABCD-1234).</summary>
    public static string InviteCode(string text)
    {
        var t = text.Trim().TrimEnd('/');
        var i = t.LastIndexOf('/');
        return (i >= 0 ? t[(i + 1)..] : t).ToUpperInvariant();
    }

    // ===================== Baixar e publicar =====================

    /// <summary>Grava a pesquisa baixada no aparelho (ou atualiza a que já existe).</summary>
    public static async Task<(LocalForm Form, bool Created, bool Updated)> SaveAsync(FormDownload download)
    {
        var def = ParseDefinition(download.Definition)
                  ?? throw new ServerFormsException("O questionário recebido do servidor não pôde ser lido. Atualize o app e tente de novo.");
        def.Id = download.ClientFormId;
        def.Version = Math.Max(1, download.Version);
        if (string.IsNullOrWhiteSpace(def.Title)) def.Title = download.Title;
        return await FormRepository.Instance.SaveDownloadedAsync(def, download.Id.ToString(), CanEdit(download.Role));
    }

    private static FormDefinition? ParseDefinition(string json)
    {
        var parsed = FormFileService.Parse(json);
        if (parsed.Form is not null) return parsed.Form;
        if (parsed.Error?.Contains("versão mais nova", StringComparison.Ordinal) == true)
            throw new ServerFormsException(parsed.Error);
        try
        {
            var def = FormJson.Deserialize<FormDefinition>(json);
            if (def?.Blocks is { Count: > 0 } && def.SchemaVersion <= FormDefinition.CurrentSchemaVersion) return def;
        }
        catch (JsonException) { }
        return null;
    }

    /// <summary>Publica a versão atual da pesquisa (cria no servidor na 1ª vez). Mesma versão = atualiza o texto.</summary>
    public static async Task<PublishResult> PublishAsync(LocalForm local, FormDefinition def, CancellationToken ct = default)
    {
        Guid? serverId = Guid.TryParse(local.ServerId, out var sid) ? sid : null;
        var body = new PublishRequest(def.Id, serverId, Math.Max(1, def.Version), def.SchemaVersion, def.Title, FormFileService.Serialize(def));
        var result = await SendAsync<PublishResult>(HttpMethod.Post, "/api/forms/publish", body, ct);
        await FormRepository.Instance.SetServerInfoAsync(local.Id, result.ServerFormId.ToString(), result.Version, null);
        return result;
    }
}
