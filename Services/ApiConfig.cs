namespace MilaCollect.Services;

/// <summary>
/// Configuração de acesso à API MilaCollect (ASP.NET Core).
/// </summary>
public static class ApiConfig
{
    // Endereço do servidor (site + API em /api), hospedado no Render. Vazio = login indisponível ("Em breve").
    public const string BaseUrl = "https://milacollect.ticslook.com";

    // Esquema de URL que a API usa para devolver o resultado do login ao app.
    // Precisa ser o mesmo do WebAuthenticatorCallbackActivity (Android).
    public const string CallbackScheme = "milacollect";

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl);
}
