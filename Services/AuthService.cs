using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace MilaCollect.Services;

/// <summary>
/// Sessão do usuário. O login é opcional: sem login o app funciona no modo visitante
/// (formulários públicos e respostas salvas só no aparelho).
///
/// O login Google é feito pela API ASP.NET com código de uso único + PKCE: o app gera um segredo (code_verifier),
/// abre {BaseUrl}/mobileauth/Google?code_challenge={SHA-256 do segredo} no navegador, a API faz o desafio OAuth com o
/// Google e redireciona para milacollect://#code=... (só um código curto, válido por 2 minutos). O app troca o código
/// + o segredo pelos tokens em POST /api/auth/troca. Outro app que capture a URL milacollect:// fica só com o código,
/// que não serve sem o segredo.
///
/// O access token (JWT) dura ~60 min; o refresh token (rotativo, ~60 dias) renova o par em
/// POST /api/auth/refresh. A sessão vale enquanto o refresh token valer: sem internet o usuário
/// continua "conectado" e a renovação acontece na próxima chamada à API.
/// </summary>
public class AuthService
{
    private static AuthService? _instance;
    public static AuthService Instance => _instance ??= new AuthService();

    private const string KeyToken = "auth_access_token";
    private const string KeyExpires = "auth_expires_at";
    private const string KeyRefresh = "auth_refresh_token";
    private const string KeyRefreshExpires = "auth_refresh_expires_at";
    private const string KeyName = "auth_name";
    private const string KeyEmail = "auth_email";
    private const string KeyPhoto = "auth_photo";

    /// <summary>Margem para renovar antes de o access token vencer.</summary>
    private static readonly TimeSpan RenewMargin = TimeSpan.FromMinutes(2);

    // O servidor gratuito pode estar "dormindo": a primeira chamada leva até ~50 s.
    // User-Agent "MilaCollect/1.5.5 (Android 14)": o servidor guarda na sessão e a administração do site mostra
    // quais versões do app ainda estão em uso (APKs até a 1.5.4 não mandam).
    internal static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(75) };
        try
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"MilaCollect/{AppInfo.Current.VersionString} (Android {DeviceInfo.Current.VersionString})");
        }
        catch { }
        return http;
    }

    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private AuthService() { }

    public event EventHandler? SessionChanged;

    public string? AccessToken { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public string? RefreshToken { get; private set; }
    public DateTimeOffset? RefreshExpiresAt { get; private set; }
    public string? DisplayName { get; private set; }
    public string? Email { get; private set; }
    /// <summary>URL da foto do perfil Google (claim "picture").</summary>
    public string? PhotoUrl { get; private set; }

    private bool AccessValid =>
        !string.IsNullOrEmpty(AccessToken) &&
        (ExpiresAt is null || ExpiresAt > DateTimeOffset.UtcNow);

    private bool RefreshValid =>
        !string.IsNullOrEmpty(RefreshToken) &&
        (RefreshExpiresAt is null || RefreshExpiresAt > DateTimeOffset.UtcNow);

    /// <summary>Conectado: o access token ainda vale ou dá para renová-lo.</summary>
    public bool IsSignedIn => AccessValid || RefreshValid;

    /// <summary>Nome para exibir e registrar nas respostas.</summary>
    public string CurrentUserLabel => IsSignedIn && !string.IsNullOrWhiteSpace(DisplayName)
        ? DisplayName!
        : "Visitante";

    /// <summary>Restaura a sessão salva. Chamar na inicialização do app.</summary>
    public async Task RestoreAsync()
    {
        try
        {
            AccessToken = await SecureStorage.Default.GetAsync(KeyToken);
            ExpiresAt = ParseUnix(await SecureStorage.Default.GetAsync(KeyExpires));
            RefreshToken = await SecureStorage.Default.GetAsync(KeyRefresh);
            RefreshExpiresAt = ParseUnix(await SecureStorage.Default.GetAsync(KeyRefreshExpires));
            DisplayName = await SecureStorage.Default.GetAsync(KeyName);
            Email = await SecureStorage.Default.GetAsync(KeyEmail);
            PhotoUrl = await SecureStorage.Default.GetAsync(KeyPhoto);

            if (!IsSignedIn) ClearAll();
        }
        catch
        {
            // SecureStorage pode falhar (ex.: backup restaurado em outro aparelho). Segue como visitante.
            SecureStorage.Default.RemoveAll();
            ClearMemory();
        }

        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <returns>true se o login foi concluído; false se o usuário cancelou.</returns>
    public async Task<bool> SignInWithGoogleAsync()
    {
        if (!ApiConfig.IsConfigured)
            throw new InvalidOperationException("O servidor do MilaCollect ainda não foi configurado.");

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        WebAuthenticatorResult result;
        try
        {
            result = await WebAuthenticator.Default.AuthenticateAsync(
                new Uri($"{ApiConfig.BaseUrl.TrimEnd('/')}/mobileauth/Google?code_challenge={challenge}"),
                new Uri($"{ApiConfig.CallbackScheme}://"));
        }
        catch (TaskCanceledException)
        {
            return false;
        }

        if (Prop(result, "error") is { Length: > 0 } erro)
            throw new InvalidOperationException(erro == "conta_bloqueada"
                ? "Esta conta foi bloqueada pela administração do MilaCollect. Se acha que é um engano, escreva para o contato da página Privacidade do site (milacollect.com/privacidade)."
                : "O Google não confirmou a conta. Tente de novo.");
        var code = Prop(result, "code");
        if (string.IsNullOrEmpty(code))
            throw new InvalidOperationException("O servidor não devolveu a sessão. Tente de novo.");

        // Troca o código de uso único (+ o segredo que só este app conhece) pelos tokens.
        LoginExchange? session;
        try
        {
            using var response = await Http.PostAsJsonAsync(Url("/api/auth/troca"), new LoginExchangeBody(code, verifier));
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(await SyncService.ErrorMessageAsync(response, CancellationToken.None));
            session = await response.Content.ReadFromJsonAsync<LoginExchange>();
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Sem conexão com o servidor para concluir o login. Tente de novo.");
        }
        if (session is null || string.IsNullOrEmpty(session.AccessToken))
            throw new InvalidOperationException("O servidor não devolveu a sessão. Tente de novo.");

        AccessToken = session.AccessToken;
        ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(session.ExpiresIn);
        RefreshToken = session.RefreshToken;
        RefreshExpiresAt = DateTimeOffset.UtcNow.AddSeconds(session.RefreshExpiresIn);
        DisplayName = string.IsNullOrWhiteSpace(session.Name) ? session.Email : session.Name;
        Email = session.Email;
        PhotoUrl = string.IsNullOrWhiteSpace(session.Picture) ? null : session.Picture;

        await SaveAsync();
        SessionChanged?.Invoke(this, EventArgs.Empty);
        return IsSignedIn;
    }

    /// <summary>
    /// Access token válido para chamar a API, renovando pelo refresh token se precisar.
    /// null = sem sessão (ou sem internet para renovar agora).
    /// </summary>
    public async Task<string?> GetAccessTokenAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && !string.IsNullOrEmpty(AccessToken) &&
            (ExpiresAt is null || ExpiresAt - RenewMargin > DateTimeOffset.UtcNow))
            return AccessToken;

        if (!RefreshValid) return null;
        var used = AccessToken;
        await _refreshLock.WaitAsync(ct);
        try
        {
            // Outra chamada pode ter renovado enquanto esperávamos.
            if (AccessToken != used && AccessValid) return AccessToken;
            return await RefreshAsync(ct) ? AccessToken : null;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Envia uma requisição autenticada à API. Se a resposta for 401, renova a sessão e tenta mais uma vez.
    /// <paramref name="build"/> é chamado a cada tentativa (uma requisição não pode ser reenviada).
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build, CancellationToken ct = default)
    {
        var token = await GetAccessTokenAsync(ct: ct);
        var response = await Http.SendAsync(WithToken(build(), token), ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized || !RefreshValid) return response;

        response.Dispose();
        token = await GetAccessTokenAsync(forceRefresh: true, ct);
        return await Http.SendAsync(WithToken(build(), token), ct);
    }

    /// <summary>Sai da conta: encerra a sessão no servidor (se houver internet) e apaga os dados locais.</summary>
    public async Task SignOutAsync()
    {
        var refresh = RefreshToken;
        ClearAll();
        SessionChanged?.Invoke(this, EventArgs.Empty);

        if (string.IsNullOrEmpty(refresh) || !ApiConfig.IsConfigured) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var _ = await Http.PostAsJsonAsync(Url("/api/auth/logout"), new RefreshBody(refresh), cts.Token);
        }
        catch
        {
            // Sem internet: o refresh token expira sozinho no servidor.
        }
    }

    private async Task<bool> RefreshAsync(CancellationToken ct)
    {
        if (!ApiConfig.IsConfigured || string.IsNullOrEmpty(RefreshToken)) return false;

        HttpResponseMessage response;
        try
        {
            response = await Http.PostAsJsonAsync(Url("/api/auth/refresh"), new RefreshBody(RefreshToken), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false; // sem internet ou servidor fora: mantém a sessão para tentar depois
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Refresh vencido, revogado ou reutilizado: a sessão acabou.
                ClearAll();
                MainThread.BeginInvokeOnMainThread(() => SessionChanged?.Invoke(this, EventArgs.Empty));
                return false;
            }
            if (!response.IsSuccessStatusCode) return false;

            var pair = await response.Content.ReadFromJsonAsync<TokenPair>(ct);
            if (pair is null || string.IsNullOrEmpty(pair.AccessToken)) return false;

            AccessToken = pair.AccessToken;
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(pair.ExpiresIn);
            RefreshToken = pair.RefreshToken;
            RefreshExpiresAt = DateTimeOffset.UtcNow.AddSeconds(pair.RefreshExpiresIn);
            await SaveAsync();
            return true;
        }
    }

    private async Task SaveAsync()
    {
        await SecureStorage.Default.SetAsync(KeyToken, AccessToken ?? "");
        await SecureStorage.Default.SetAsync(KeyExpires, ExpiresAt?.ToUnixTimeSeconds().ToString() ?? "");
        await SecureStorage.Default.SetAsync(KeyRefresh, RefreshToken ?? "");
        await SecureStorage.Default.SetAsync(KeyRefreshExpires, RefreshExpiresAt?.ToUnixTimeSeconds().ToString() ?? "");
        await SecureStorage.Default.SetAsync(KeyName, DisplayName ?? "");
        await SecureStorage.Default.SetAsync(KeyEmail, Email ?? "");
        await SecureStorage.Default.SetAsync(KeyPhoto, PhotoUrl ?? "");
    }

    private void ClearAll()
    {
        foreach (var key in new[] { KeyToken, KeyExpires, KeyRefresh, KeyRefreshExpires, KeyName, KeyEmail, KeyPhoto })
            SecureStorage.Default.Remove(key);
        ClearMemory();
    }

    private void ClearMemory()
    {
        AccessToken = null;
        ExpiresAt = null;
        RefreshToken = null;
        RefreshExpiresAt = null;
        DisplayName = null;
        Email = null;
        PhotoUrl = null;
    }

    private static HttpRequestMessage WithToken(HttpRequestMessage request, string? token)
    {
        if (!string.IsNullOrEmpty(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    internal static string Url(string path) => $"{ApiConfig.BaseUrl.TrimEnd('/')}{path}";

    private static string? Prop(WebAuthenticatorResult result, string key) =>
        result.Properties.TryGetValue(key, out var value) && value is not null ? Uri.UnescapeDataString(value) : null;

    private static DateTimeOffset? ParseUnix(string? value) =>
        long.TryParse(value, out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record LoginExchangeBody(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("codeVerifier")] string CodeVerifier);

    private sealed record LoginExchange(
        [property: JsonPropertyName("accessToken")] string AccessToken,
        [property: JsonPropertyName("expiresIn")] int ExpiresIn,
        [property: JsonPropertyName("refreshToken")] string RefreshToken,
        [property: JsonPropertyName("refreshExpiresIn")] int RefreshExpiresIn,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("email")] string? Email,
        [property: JsonPropertyName("picture")] string? Picture);

    private sealed record RefreshBody([property: JsonPropertyName("refreshToken")] string RefreshToken);

    private sealed record TokenPair(
        [property: JsonPropertyName("accessToken")] string AccessToken,
        [property: JsonPropertyName("expiresIn")] int ExpiresIn,
        [property: JsonPropertyName("refreshToken")] string RefreshToken,
        [property: JsonPropertyName("refreshExpiresIn")] int RefreshExpiresIn);
}
