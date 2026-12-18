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
using MilaCollect.Shared;

namespace MilaCollect.Api;

/// <summary>
/// Registra a API no host. O mesmo código roda sozinho (projeto Api) ou dentro do site (projeto Web),
/// que é o que vai para o container: um processo só serve o site e a API em /api.
/// </summary>
public static class ApiSetup
{
    public const string ApiPolicy = "api";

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
        });

        services.AddSingleton(TimeProvider.System);
        services.Configure<JwtOptions>(config.GetSection(JwtOptions.Section));
        services.Configure<B2Options>(config.GetSection(B2Options.Section));
        services.AddSingleton<IMediaStorage, B2MediaStorage>();
        services.AddScoped<TokenService>();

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
            });
        }

        services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicy, p => p
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme, AuthSchemes.Site)
                .RequireAuthenticatedUser());

        return builder;
    }

    /// <summary>Middlewares que precisam vir antes de tudo (proxy, autenticação).</summary>
    public static WebApplication UseMilaCollectApi(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }

    public static WebApplication MapMilaCollectApi(this WebApplication app)
    {
        // Ping do UptimeRobot: NÃO acessa o banco (o Neon pode dormir em paz).
        app.MapGet("/api/health", () => Results.Ok(new HealthResponse("ok", "MilaCollect", Version, DateTime.UtcNow)));

        app.MapAuthEndpoints();
        app.MapSyncEndpoints();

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
