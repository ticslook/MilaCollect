namespace MilaCollect.Services;

/// <summary>
/// Sessão do usuário. O login é opcional: sem login o app funciona no modo visitante
/// (formulários públicos e respostas salvas só no aparelho).
///
/// O login Google é feito pela API ASP.NET: o app abre {BaseUrl}/mobileauth/Google no navegador,
/// a API faz o desafio OAuth com o Google, emite o token próprio e redireciona para
/// milacollect://#access_token=...&amp;expires_in=...&amp;name=...&amp;email=...&amp;picture=...
/// </summary>
public class AuthService
{
    private static AuthService? _instance;
    public static AuthService Instance => _instance ??= new AuthService();

    private const string KeyToken = "auth_access_token";
    private const string KeyExpires = "auth_expires_at";
    private const string KeyName = "auth_name";
    private const string KeyEmail = "auth_email";
    private const string KeyPhoto = "auth_photo";

    private AuthService() { }

    public event EventHandler? SessionChanged;

    public string? AccessToken { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public string? DisplayName { get; private set; }
    public string? Email { get; private set; }
    /// <summary>URL da foto do perfil Google (claim "picture").</summary>
    public string? PhotoUrl { get; private set; }

    public bool IsSignedIn =>
        !string.IsNullOrEmpty(AccessToken) &&
        (ExpiresAt is null || ExpiresAt > DateTimeOffset.UtcNow);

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
            var expires = await SecureStorage.Default.GetAsync(KeyExpires);
            ExpiresAt = long.TryParse(expires, out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
            DisplayName = await SecureStorage.Default.GetAsync(KeyName);
            Email = await SecureStorage.Default.GetAsync(KeyEmail);
            PhotoUrl = await SecureStorage.Default.GetAsync(KeyPhoto);

            if (!IsSignedIn) ClearMemory();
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

        WebAuthenticatorResult result;
        try
        {
            result = await WebAuthenticator.Default.AuthenticateAsync(
                new Uri($"{ApiConfig.BaseUrl.TrimEnd('/')}/mobileauth/Google"),
                new Uri($"{ApiConfig.CallbackScheme}://"));
        }
        catch (TaskCanceledException)
        {
            return false;
        }

        AccessToken = result.AccessToken;
        ExpiresAt = result.ExpiresIn;
        result.Properties.TryGetValue("name", out var name);
        result.Properties.TryGetValue("email", out var email);
        DisplayName = string.IsNullOrWhiteSpace(name) ? email : Uri.UnescapeDataString(name);
        Email = email is null ? null : Uri.UnescapeDataString(email);
        result.Properties.TryGetValue("picture", out var picture);
        PhotoUrl = picture is null ? null : Uri.UnescapeDataString(picture);

        await SecureStorage.Default.SetAsync(KeyToken, AccessToken ?? "");
        await SecureStorage.Default.SetAsync(KeyExpires, ExpiresAt?.ToUnixTimeSeconds().ToString() ?? "");
        await SecureStorage.Default.SetAsync(KeyName, DisplayName ?? "");
        await SecureStorage.Default.SetAsync(KeyEmail, Email ?? "");
        await SecureStorage.Default.SetAsync(KeyPhoto, PhotoUrl ?? "");

        SessionChanged?.Invoke(this, EventArgs.Empty);
        return IsSignedIn;
    }

    public void SignOut()
    {
        SecureStorage.Default.Remove(KeyToken);
        SecureStorage.Default.Remove(KeyExpires);
        SecureStorage.Default.Remove(KeyName);
        SecureStorage.Default.Remove(KeyEmail);
        SecureStorage.Default.Remove(KeyPhoto);
        ClearMemory();
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearMemory()
    {
        AccessToken = null;
        ExpiresAt = null;
        DisplayName = null;
        Email = null;
        PhotoUrl = null;
    }
}
