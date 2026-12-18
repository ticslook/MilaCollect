namespace MilaCollect.Services;

/// <summary>
/// Configuração de acesso à API MilaCollect (ASP.NET Core).
/// </summary>
public static class ApiConfig
{
    // Endereço da API. Enquanto não houver servidor publicado, o login Google fica indisponível.
    // Exemplo: "https://api.milacollect.com.br"
    public const string BaseUrl = "";

    // Esquema de URL que a API usa para devolver o resultado do login ao app.
    // Precisa ser o mesmo do WebAuthenticatorCallbackActivity (Android).
    public const string CallbackScheme = "milacollect";

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl);
}
