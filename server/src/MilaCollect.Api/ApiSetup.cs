using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Storage;
using MilaCollect.Api.Sync;
using MilaCollect.Api.Forms;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using MilaCollect.Shared;

namespace MilaCollect.Api;

/// <summary>
/// Registra a API no host. O mesmo código roda sozinho (projeto Api) ou dentro do site (projeto Web),
/// que é o que vai para o container: um processo só serve o site e a API em /api.
/// </summary>
public static class ApiSetup
{
    public const string ApiPolicy = "api";
    public const string AuthRateLimit = "login";
    public const string AccountRateLimit = "conta";

    /// <summary>IP de quem fez a requisição (já resolvido pelo UseForwardedHeaders).</summary>
    public static string ClientIp(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "desconhecido";

    public static string Version { get; } =
        typeof(ApiSetup).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public static WebApplicationBuilder AddMilaCollectApi(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var services = builder.Services;

        // Render informa a porta em PORT; localmente fica a de launchSettings.
        if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
            builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

        // Atrás do proxy do Render: confia em X-Forwarded-Proto/For (o HTTPS termina no proxy).
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
            // Só o último endereço da lista (o que o proxy do Render acrescentou). Os anteriores vêm do visitante e
            // podem ser inventados: usá-los deixaria burlar o limite por IP (teste em SegurancaTests).
            o.ForwardLimit = 1;
        });
        services.Configure<LimitsOptions>(config.GetSection(LimitsOptions.Section));
        services.AddMemoryCache();
        services.AddSingleton<MobileLoginCodes>();
        services.AddSingleton<AppWebSessions>();

        services.AddSingleton(TimeProvider.System);
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.Configure<B2Options>(config.GetSection(B2Options.Section));
        services.AddSingleton<IMediaStorage, B2MediaStorage>();
        services.AddScoped<TokenService>();
        services.AddScoped<FormService>();
        services.AddScoped<FormEditorService>();
        services.AddScoped<ResponseService>();
        services.AddScoped<PublicLinkService>();
        services.AddScoped<FormTrash>();
        services.AddScoped<MilaCollect.Api.Admin.AdminService>();
        services.AddHostedService<FormTrashCleanup>();
        services.AddSingleton<Dashboard.DashboardNotifier>();
        services.AddScoped<Dashboard.DashboardService>();

        // Enums como texto no JSON ("Owner", "Public"): mais legível para o app e para quem depura.
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        // Limites de taxa: link público por IP e por pesquisa (padrão 600 envios a cada 10 min) e rotas da escrita por conta (padrão 60/min).
        var limits = config.GetSection(LimitsOptions.Section).Get<LimitsOptions>() ?? new LimitsOptions();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.ContentType = "application/json";
                await ctx.HttpContext.Response.WriteAsJsonAsync(new ApiError("muitos_envios",
                    "Muitos envios seguidos. Espere alguns minutos e tente de novo."), ct);
            };
            o.AddPolicy(FormEndpoints.PublicRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                ClientIp(http) + "|" + (http.GetRouteValue("slug") as string ?? "").ToLowerInvariant(),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(10, limits.LinkPublicoPorIp), Window = TimeSpan.FromMinutes(10), QueueLimit = 0
                }));
            // Login (site e app) e renovação de sessão: por IP (folga para uma turma inteira atrás do mesmo Wi-Fi).
            o.AddPolicy(AuthRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
                ClientIp(http),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 100, Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
            // Rotas que gravam (sincronizar, publicar, convites): por conta; sem conta, por IP.
            o.AddPolicy(AccountRateLimit, http => RateLimitPartition.GetSlidingWindowLimiter(
                http.User.UserId() is Guid uid ? "u:" + uid : "ip:" + ClientIp(http),
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(10, limits.RequestsPerMinute), Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
                }));
        });

        // Banco: ConnectionStrings__Default (Neon). Sem ele, o site e o /api/health continuam no ar.
        var connection = ConnectionStrings.Normalize(config.GetConnectionString("Default"));
        services.AddDbContext<AppDbContext>(o =>
        {
            if (connection is not null) o.UseNpgsql(connection, npg => npg.EnableRetryOnFailure(3));
            else o.UseNpgsql("Host=nao-configurado;Database=nao-configurado");
        });
        if (connection is not null)
            services.AddDataProtection().SetApplicationName("MilaCollect").PersistKeysToDbContext<AppDbContext>();

        // Autenticação: JWT para a API (app), cookie para o site e cookie temporário para o retorno do Google.
        var jwt = config.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
        var auth = services.AddAuthentication(o =>
            {
                o.DefaultScheme = AuthSchemes.Site;
                o.DefaultChallengeScheme = AuthSchemes.Site;
            })
            .AddCookie(AuthSchemes.Site, o =>
            {
                o.Cookie.Name = "milacollect.sessao";
                o.Cookie.HttpOnly = true;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.LoginPath = "/entrar";
                o.SlidingExpiration = true;
                o.ExpireTimeSpan = TimeSpan.FromDays(30);
                // Na API, sem login = 401/403 (o app trata), e não redirecionamento para a página do site.
                o.Events.OnRedirectToLogin = ctx => ApiOuRedireciona(ctx, StatusCodes.Status401Unauthorized);
                o.Events.OnRedirectToAccessDenied = ctx => ApiOuRedireciona(ctx, StatusCodes.Status403Forbidden);
            })
            .AddCookie(AuthSchemes.External, o =>
            {
                o.Cookie.Name = "milacollect.externo";
                o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    // Sem chave configurada, nenhum token é aceito (chave aleatória descartável).
                    IssuerSigningKey = jwt.IsConfigured ? jwt.Key() : new SymmetricSecurityKey(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                    NameClaimType = "name",
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });

        var googleId = config["Authentication:Google:ClientId"];
        var googleSecret = config["Authentication:Google:ClientSecret"];
        if (!string.IsNullOrWhiteSpace(googleId) && !string.IsNullOrWhiteSpace(googleSecret))
        {
            auth.AddGoogle(AuthSchemes.Google, o =>
            {
                o.ClientId = googleId;
                o.ClientSecret = googleSecret;
                o.SignInScheme = AuthSchemes.External;
                o.CallbackPath = "/signin-google";
                o.Scope.Add("profile");
                o.Scope.Add("email");
                o.ClaimActions.MapJsonKey("picture", "picture");
                // Sempre mostra a escolha de conta: depois de "Sair", dá para entrar com outra conta Google
                // (sem isso o Google reaproveita a sessão do navegador e entra direto na anterior).
                o.Events.OnRedirectToAuthorizationEndpoint = ctx =>
                {
                    ctx.Response.Redirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(ctx.RedirectUri, "prompt", "select_account"));
                    return Task.CompletedTask;
                };
            });
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicy, p => p
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, AuthSchemes.Site)
                .RequireAuthenticatedUser());

        return builder;
    }

    /// <summary>
    /// Cabeçalhos do proxy (IP real, HTTPS, host). Fica separado do UseMilaCollectApi para o site chamá-lo antes do
    /// redirecionamento de endereço (HostCanonico) e uma vez só.
    /// </summary>
    public static WebApplication UseMilaCollectForwardedHeaders(this WebApplication app)
    {
        app.UseForwardedHeaders();
        return app;
    }

    /// <summary>Autenticação, autorização e limites de taxa (o UseMilaCollectForwardedHeaders vem antes).</summary>
    public static WebApplication UseMilaCollectApi(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        return app;
    }

    public static WebApplication MapMilaCollectApi(this WebApplication app)
    {
        // Ping do UptimeRobot: NÃO acessa o banco (o Neon pode dormir em paz).
        app.MapGet("/api/health", () => Results.Ok(new HealthResponse("ok", "MilaCollect", Version, DateTime.UtcNow)));
        // Versão mais nova do app (atualização dentro do app). Sem login e sem banco; o app consulta 1x por dia.
        app.MapGet("/api/app/latest", (IConfiguration config) => Results.Ok(AppRelease.From(config)));

        app.MapAuthEndpoints();
        app.MapSyncEndpoints();
        app.MapFormEndpoints();

        // Qualquer outra rota /api inexistente responde 404 em JSON (e não a página do site).
        app.Map("/api/{**resto}", () => Results.Json(new ApiError("nao_encontrado", "Rota da API não encontrada."),
            statusCode: StatusCodes.Status404NotFound));
        return app;
    }

    /// <summary>Aplica as migrations ao iniciar (Database__MigrateOnStartup, padrão true quando há banco).</summary>
    public static async Task MigrateDatabaseAsync(this WebApplication app)
    {
        var config = app.Configuration;
        if (ConnectionStrings.Normalize(config.GetConnectionString("Default")) is null)
        {
            app.Logger.LogWarning("ConnectionStrings__Default não definida: rodando sem banco (login e dados indisponíveis).");
            return;
        }
        if (!config.GetValue("Database:MigrateOnStartup", true)) return;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        try
        {
            await db.Database.MigrateAsync();
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Falha ao aplicar as migrations. O site continua no ar; verifique o banco.");
        }

        // Cópias automáticas da regra antiga de sincronização (ver Forms/StrayCopies). Sem "aplicar", só registra no log.
        try
        {
            var apply = string.Equals(config["Reparo:CopiasAutomaticas"], "aplicar", StringComparison.OrdinalIgnoreCase);
            await Forms.StrayCopies.RunAtStartupAsync(db, app.Logger, apply);
        }
        catch (Exception ex)
        {
            app.Logger.LogError(ex, "Falha no reparo de cópias automáticas. O site continua no ar.");
        }

        if (!app.Services.GetRequiredService<IOptions<JwtOptions>>().Value.IsConfigured)
            app.Logger.LogWarning("Jwt__SigningKey não definida (mínimo 32 caracteres): o login do app fica indisponível.");
    }

    private static Task ApiOuRedireciona(RedirectContext<CookieAuthenticationOptions> ctx, int status)
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
            ctx.Response.StatusCode = status;
        else
            ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    }

    public static Guid? UserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var id) ? id : null;
}
