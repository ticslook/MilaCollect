using System.Text;
using MilaCollect.Web.Components.Shared;

namespace MilaCollect.Web.Publico;

/// <summary>
/// robots.txt e sitemap.xml. Só as páginas públicas entram no mapa; áreas com login, a API, o login do app e os
/// links de resposta (/r/…) ficam fora da busca (essas páginas também levam noindex).
/// </summary>
public static class Buscadores
{
    /// <summary>Páginas públicas, na ordem de importância.</summary>
    public static readonly (string Caminho, string Frequencia, string Prioridade)[] Paginas =
    [
        ("/", "weekly", "1.0"),
        ("/baixar", "monthly", "0.9"),
        ("/sobre", "monthly", "0.8"),
        ("/privacidade", "yearly", "0.3"),
        ("/termos", "yearly", "0.3"),
    ];

    public static string Robots(IConfiguration config)
    {
        var b = Seo.Base(config);
        return $"""
            User-agent: *
            Allow: /
            Disallow: /api/
            Disallow: /mobileauth/
            Disallow: /signin-google
            Disallow: /conta/
            Disallow: /entrar
            Disallow: /convite
            Disallow: /pesquisas
            Disallow: /r/
            Disallow: /admin

            Sitemap: {b}/sitemap.xml

            """;
    }

    public static string Sitemap(IConfiguration config)
    {
        var b = Seo.Base(config);
        var sb = new StringBuilder();
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("""<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">""");
        foreach (var (caminho, freq, prio) in Paginas)
            sb.AppendLine($"  <url><loc>{b}{caminho}</loc><changefreq>{freq}</changefreq><priority>{prio}</priority></url>");
        sb.AppendLine("</urlset>");
        return sb.ToString();
    }
}
