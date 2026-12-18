namespace MilaCollect.Web.Publico;

/// <summary>
/// Endereço principal do site (Site__CanonicalHost, ex.: milacollect.com). Páginas abertas por outro endereço
/// (milacollect.com.br, www., milacollect.ticslook.com, *.onrender.com) vão com 301 para https://{principal}, mantendo
/// caminho e query. Vazio = desligado. Ficam de fora: a API e o login do app (o APK 1.1 chama milacollect.ticslook.com),
/// o retorno do Google, o Blazor, métodos que não sejam GET/HEAD e o próprio computador (localhost).
/// </summary>
public static class HostCanonico
{
    public const string ConfigKey = "Site:CanonicalHost";

    private static readonly string[] PrefixosLivres =
        ["/api", "/mobileauth", "/signin-google", "/_blazor", "/_framework", "/.well-known"];

    /// <summary>Endereço para onde redirecionar, ou null se a requisição segue normalmente.</summary>
    public static string? Destino(string? canonical, string method, string host, string path, string query)
    {
        canonical = Normalizar(canonical);
        if (canonical is null) return null;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)) return null;

        var atual = Normalizar(host);
        if (atual is null || atual == canonical || atual is "localhost" or "127.0.0.1" or "[::1]") return null;

        var caminho = new PathString(string.IsNullOrEmpty(path) ? "/" : path);
        foreach (var p in PrefixosLivres)
            if (caminho.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)) return null;

        return $"https://{canonical}{caminho.ToUriComponent()}{query}";
    }

    /// <summary>Só o nome do host, em minúsculas e sem porta ("Milacollect.com:443" → "milacollect.com").</summary>
    private static string? Normalizar(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var h = host.Trim().ToLowerInvariant();
        if (h.StartsWith("https://")) h = h[8..];
        else if (h.StartsWith("http://")) h = h[7..];
        h = h.TrimEnd('/');
        if (!h.StartsWith('['))
        {
            var dois = h.IndexOf(':');
            if (dois >= 0) h = h[..dois];
        }
        return h.Length == 0 ? null : h;
    }

    /// <summary>Precisa vir depois do UseForwardedHeaders (o Host real chega no X-Forwarded-Host do Render).</summary>
    public static IApplicationBuilder UseHostCanonico(this IApplicationBuilder app, IConfiguration config) =>
        app.Use(async (ctx, next) =>
        {
            var destino = Destino(config[ConfigKey], ctx.Request.Method, ctx.Request.Host.Value ?? "",
                ctx.Request.Path.Value ?? "/", ctx.Request.QueryString.Value ?? "");
            if (destino is null) { await next(); return; }
            ctx.Response.StatusCode = StatusCodes.Status301MovedPermanently;
            ctx.Response.Headers.Location = destino;
        });
}
