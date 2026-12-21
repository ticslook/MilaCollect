using MilaCollect.Web.Publico;
using Microsoft.AspNetCore.ResponseCompression;
using MilaCollect.Api;
using MilaCollect.Web.Components;

// Um processo só serve o site (Blazor, páginas públicas em SSR estático) e a API em /api.
var builder = WebApplication.CreateBuilder(args);
builder.AddMilaCollectApi();

// O site é SSR estático; só o editor de pesquisas é interativo (Blazor Server).
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["image/svg+xml"]);
});

var app = builder.Build();

// Endereço principal (Site__CanonicalHost): outros domínios redirecionam com 301 antes de qualquer outra coisa
// (inclusive do pedido de login). A API e o login do app ficam de fora. O proxy do Render manda o host real nos
// cabeçalhos X-Forwarded-*, por isso o UseMilaCollectForwardedHeaders vem antes (uma vez só; o UseMilaCollectApi não o repete).
app.UseMilaCollectForwardedHeaders();
app.UseHostCanonico(app.Configuration);

// Páginas de erro do site só fora da API (a API responde JSON). Precisa vir ANTES do UseRouting:
// a reexecução em /not-found refaz o roteamento; depois dele o 404 saía com corpo vazio.
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));
app.UseRouting();

app.UseMilaCollectApi();
app.UseResponseCompression();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Cabeçalhos de segurança básicos para todas as respostas.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    // Em desenvolvimento a página pode ser embutida (prints automáticos em server\docs\prints).
    if (!app.Environment.IsDevelopment()) h.XFrameOptions = "DENY";
    // O link público (/r/...) pode usar a câmera (foto) e a localização do navegador; o resto do site não.
    h["Permissions-Policy"] = ctx.Request.Path.StartsWithSegments("/r")
        ? "camera=(self), microphone=(), geolocation=(self)"
        : "camera=(), microphone=(), geolocation=()";
    await next();
});

app.UseAntiforgery();

app.MapStaticAssets();
app.MapMilaCollectApi();
// Para os buscadores: robots.txt e sitemap.xml só com as páginas públicas (o endereço é sempre o principal).
app.MapMethods("/robots.txt", ["GET", "HEAD"], (IConfiguration config) => Results.Text(Buscadores.Robots(config), "text/plain; charset=utf-8"));
app.MapMethods("/sitemap.xml", ["GET", "HEAD"], (IConfiguration config) => Results.Text(Buscadores.Sitemap(config), "application/xml; charset=utf-8"));
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.MigrateDatabaseAsync();
app.Run();
