using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MilaCollect.Api.Admin;
using MilaCollect.Api.Data;
using MilaCollect.Api.Storage;
using MilaCollect.Shared;

namespace MilaCollect.Api.Auth;

public static class AuthSchemes
{
    /// <summary>Cookie temporário com o resultado do Google (só durante o login).</summary>
    public const string External = "External";
    /// <summary>Cookie de sessão do site.</summary>
    public const string Site = "Site";
    /// <summary>Esquema que diz se o login Google foi configurado.</summary>
    public const string Google = GoogleDefaults.AuthenticationScheme;
}

public static class AuthEndpoints
{
    /// <summary>Esquema de retorno para o app (WebAuthenticator). Ver ApiConfig.CallbackScheme no app.</summary>
    public const string AppCallbackScheme = "milacollect";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        // Fluxo do app: WebAuthenticator abre esta URL; no fim volta para milacollect://#access_token=...
        // Com ?code_challenge= (app 1.3+): volta só com um código de uso único (milacollect://#code=...), trocado
        // pelos tokens em POST /api/auth/troca. Sem ele (APK 1.1/1.2): tokens na URL, enquanto Auth__LoginAntigo=true.
        app.MapGet("/mobileauth/{scheme}", MobileAuthAsync).ExcludeFromDescription().RequireRateLimiting(ApiSetup.AuthRateLimit);

        // Login do site (cookie). ?voltar=/caminho
        app.MapGet("/conta/entrar", SiteLoginAsync).ExcludeFromDescription().RequireRateLimiting(ApiSetup.AuthRateLimit);
        app.MapGet("/conta/sair", async (HttpContext http) =>
        {
            await http.SignOutAsync(AuthSchemes.Site);
            return Results.Redirect("/");
        }).ExcludeFromDescription();

        // WebView do app: troca o código de uso único (AppWebSessions) por um cookie do site curto e abre a página.
        app.MapGet("/conta/app", async (string? c, HttpContext http, AppWebSessions sessions, AppDbContext db, CancellationToken ct) =>
        {
            var entry = sessions.Redeem(c);
            var user = entry is { } e ? await db.Users.FindAsync([e.UserId], ct) : null;
            if (user is null || entry is null)
                return Results.Content("<!doctype html><meta charset=utf-8><meta name=viewport content=\"width=device-width\">" +
                    "<p style=\"font-family:sans-serif;padding:24px\">O link expirou. Volte ao app e abra o painel de novo.</p>",
                    "text/html; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Name),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim("picture", user.PictureUrl ?? ""),
                new Claim(AppWebSessions.AppClaim, "1")
            }, AuthSchemes.Site);
            await http.SignInAsync(AuthSchemes.Site, new ClaimsPrincipal(identity),
                new AuthenticationProperties { IsPersistent = false, ExpiresUtc = DateTimeOffset.UtcNow.Add(AppWebSessions.CookieLifetime) });
            return Results.Redirect(entry.Value.Path);
        }).ExcludeFromDescription().RequireRateLimiting(ApiSetup.AuthRateLimit);

        var api = app.MapGroup("/api");

        // O app pede o código para abrir o painel da pesquisa na WebView (só dono e editor).
        api.MapPost("/auth/web-session", async (WebSessionRequest body, ClaimsPrincipal p, AppDbContext db, AppWebSessions sessions,
            Forms.FormService forms, HttpContext http, CancellationToken ct) =>
        {
            var me = await FindUserAsync(p, db, ct);
            if (me is null) return Results.Unauthorized();
            var role = await forms.RoleAsync(body.FormId, me.Id, ct);
            if (!Forms.FormService.CanSeeAll(role))
                return Results.Json(new ApiError("sem_permissao", "Só o dono e os editores veem o painel desta pesquisa."),
                    statusCode: StatusCodes.Status403Forbidden);
            var code = sessions.Issue(me.Id, $"/pesquisas/{body.FormId}/painel");
            return Results.Ok(new WebSessionResponse($"{Forms.FormEndpoints.BaseUrl(http)}/conta/app?c={code}"));
        }).RequireAuthorization(ApiSetup.ApiPolicy).RequireRateLimiting(ApiSetup.AccountRateLimit);

        api.MapPost("/auth/troca", async (LoginExchangeRequest body, MobileLoginCodes codes, AppDbContext db, TokenService tokens,
            HttpContext http, IOptions<JwtOptions> jwt, CancellationToken ct) =>
        {
            if (!jwt.Value.IsConfigured) return NotConfigured("Jwt__SigningKey");
            var userId = codes.Redeem(body.Code, body.CodeVerifier);
            var user = userId is Guid id ? await db.Users.FindAsync([id], ct) : null;
            if (user is null)
                return Results.Json(new ApiError("codigo_invalido", "O login não foi concluído. Tente entrar de novo."),
                    statusCode: StatusCodes.Status401Unauthorized);
            if (user.BlockedAt is not null)
                return Results.Json(new ApiError("conta_bloqueada", ContaStatus.MensagemBloqueada), statusCode: StatusCodes.Status403Forbidden);
            AppVersions.Record(user, http, AppVersions.SemVersaoLoginNovo, substituir: true);
            var pair = await tokens.IssueAsync(user, ClientOf(http), ct: ct);
            await http.RequestServices.GetRequiredService<EventLog>().AddAsync(AdminEventKinds.LoginApp, user,
                detail: "Versão " + user.AppVersion, ct: ct);
            return Results.Ok(new LoginExchangeResponse(pair.AccessToken, pair.ExpiresIn, pair.RefreshToken, pair.RefreshExpiresIn,
                user.Name, user.Email, user.PictureUrl));
        }).RequireRateLimiting(ApiSetup.AuthRateLimit);

        api.MapPost("/auth/refresh", async (RefreshRequest body, TokenService tokens, HttpContext http, IOptions<JwtOptions> jwt, CancellationToken ct) =>
        {
            if (!jwt.Value.IsConfigured) return NotConfigured("Jwt__SigningKey");
            var (pair, failure) = await tokens.RefreshAsync(body.RefreshToken, ClientOf(http), ct,
                u => AppVersions.Record(u, http, AppVersions.SemVersao, substituir: false));
            if (failure == RefreshFailure.Blocked)
                return Results.Json(new ApiError("conta_bloqueada", ContaStatus.MensagemBloqueada), statusCode: StatusCodes.Status401Unauthorized);
            return pair is not null
                ? Results.Ok(pair)
                : Results.Json(new ApiError("refresh_invalido", failure switch
                {
                    RefreshFailure.Expired => "Sessão expirada. Entre de novo com o Google.",
                    RefreshFailure.Reused => "Sessão encerrada por segurança. Entre de novo com o Google.",
                    _ => "Sessão inválida. Entre de novo com o Google."
                }), statusCode: StatusCodes.Status401Unauthorized);
        }).RequireRateLimiting(ApiSetup.AuthRateLimit);

        api.MapPost("/auth/logout", async (RefreshRequest body, TokenService tokens, CancellationToken ct) =>
        {
            await tokens.RevokeAsync(body.RefreshToken, ct);
            return Results.NoContent();
        });

        api.MapGet("/me", async (ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var me = await FindUserAsync(user, db, ct);
            return me is null
                ? Results.Unauthorized()
                : Results.Ok(new MeResponse(me.Id, me.Name, me.Email, me.PictureUrl, me.CreatedAt));
        }).RequireAuthorization(ApiSetup.ApiPolicy);

        // LGPD: apaga a conta, as pesquisas de que é dono (com respostas) e a mídia no B2.
        api.MapDelete("/me", async (ClaimsPrincipal user, AppDbContext db, IMediaStorage storage, ILoggerFactory logs, CancellationToken ct) =>
        {
            var me = await FindUserAsync(user, db, ct);
            if (me is null) return Results.Unauthorized();

            var keys = await db.MediaFiles.IgnoreQueryFilters()
                .Where(m => m.Response!.Form!.OwnerId == me.Id || m.Response!.SubmittedById == me.Id)
                .Select(m => m.ObjectKey).ToListAsync(ct);
            if (keys.Count > 0 && !storage.IsConfigured)
                return Results.Json(new ApiError("armazenamento", "Não foi possível apagar as fotos e áudios agora. Tente mais tarde."),
                    statusCode: StatusCodes.Status503ServiceUnavailable);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Respostas enviadas por esta pessoa em pesquisas de outros também saem.
            await db.Responses.Where(r => r.SubmittedById == me.Id).ExecuteDeleteAsync(ct);
            db.Users.Remove(me); // cascata: tokens, pesquisas próprias (versões, respostas, mídia, link), participações
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            try
            {
                if (keys.Count > 0) await storage.DeleteAsync(keys, ct);
            }
            catch (Exception ex)
            {
                // Os dados já saíram do banco; registra só a quantidade (sem dados pessoais) para limpeza manual.
                logs.CreateLogger("Conta").LogError(ex, "Falha ao apagar {Count} arquivos de mídia de uma conta excluída", keys.Count);
            }
            return Results.NoContent();
        }).RequireAuthorization(ApiSetup.ApiPolicy);
    }

    private static async Task<IResult> MobileAuthAsync(string scheme, HttpContext http, IAuthenticationSchemeProvider schemes,
        AppDbContext db, TokenService tokens, MobileLoginCodes codes, IConfiguration config, IOptions<JwtOptions> jwt,
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "code_challenge")] string? challenge, CancellationToken ct)
    {
        var pkce = !string.IsNullOrEmpty(challenge);
        if (pkce && !MobileLoginCodes.IsValidChallenge(challenge))
            return Results.Redirect($"{AppCallbackScheme}://#error=login_invalido");
        if (!pkce && !config.GetValue("Auth:LoginAntigo", true))
            return Results.Redirect($"{AppCallbackScheme}://#error=atualize_o_app");

        if (!string.Equals(scheme, "Google", StringComparison.OrdinalIgnoreCase))
            return Results.NotFound();
        if (await schemes.GetSchemeAsync(AuthSchemes.Google) is null)
            return NotConfigured("Authentication__Google__ClientId e Authentication__Google__ClientSecret");
        if (!jwt.Value.IsConfigured)
            return NotConfigured("Jwt__SigningKey");

        var result = await http.AuthenticateAsync(AuthSchemes.External);
        if (!result.Succeeded || result.Principal is null)
        {
            // Volta para esta mesma URL (com o code_challenge) depois do Google.
            return Results.Challenge(new AuthenticationProperties { RedirectUri = http.Request.Path + http.Request.QueryString },
                [AuthSchemes.Google]);
        }

        var user = await UpsertUserAsync(result.Principal, db, ct);
        await http.SignOutAsync(AuthSchemes.External);
        if (user is null) return Results.Redirect($"{AppCallbackScheme}://#error=login_invalido");
        var eventos = http.RequestServices.GetRequiredService<EventLog>();
        if (user.BlockedAt is not null)
        {
            await eventos.AddAsync(AdminEventKinds.LoginRecusado, user, detail: "App", ct: ct);
            return Results.Redirect($"{AppCallbackScheme}://#error=conta_bloqueada");
        }

        if (pkce)
            return Results.Redirect($"{AppCallbackScheme}://#code={Uri.EscapeDataString(codes.Issue(user.Id, challenge!))}");

        // Fluxo antigo (APK 1.1/1.2): tokens direto na URL. Desligar com Auth__LoginAntigo=false quando todos atualizarem.
        AppVersions.Record(user, http, AppVersions.LoginAntigo, substituir: true);
        var pair = await tokens.IssueAsync(user, ClientOf(http), ct: ct);
        await eventos.AddAsync(AdminEventKinds.LoginApp, user, detail: "Versão " + user.AppVersion + " (login antigo)", ct: ct);
        var fragment = string.Join("&", new Dictionary<string, string?>
        {
            ["access_token"] = pair.AccessToken,
            ["expires_in"] = pair.ExpiresIn.ToString(),
            ["refresh_token"] = pair.RefreshToken,
            ["refresh_expires_in"] = pair.RefreshExpiresIn.ToString(),
            ["name"] = user.Name,
            ["email"] = user.Email,
            ["picture"] = user.PictureUrl ?? ""
        }.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value ?? "")}"));
        return Results.Redirect($"{AppCallbackScheme}://#{fragment}");
    }

    private static async Task<IResult> SiteLoginAsync(HttpContext http, IAuthenticationSchemeProvider schemes, AppDbContext db,
        string? voltar, CancellationToken ct)
    {
        var back = voltar is { Length: > 0 } v && v.StartsWith('/') && !v.StartsWith("//") ? v : "/";
        if (await schemes.GetSchemeAsync(AuthSchemes.Google) is null)
            return Results.Redirect("/entrar?indisponivel=1");

        var result = await http.AuthenticateAsync(AuthSchemes.External);
        if (!result.Succeeded || result.Principal is null)
            return Results.Challenge(new AuthenticationProperties { RedirectUri = $"/conta/entrar?voltar={Uri.EscapeDataString(back)}" },
                [AuthSchemes.Google]);

        var user = await UpsertUserAsync(result.Principal, db, ct);
        await http.SignOutAsync(AuthSchemes.External);
        if (user is null) return Results.Redirect("/entrar?erro=1");
        var eventos = http.RequestServices.GetRequiredService<EventLog>();
        if (user.BlockedAt is not null)
        {
            await eventos.AddAsync(AdminEventKinds.LoginRecusado, user, detail: "Site", ct: ct);
            return Results.Redirect("/entrar?bloqueada=1");
        }
        await eventos.AddAsync(AdminEventKinds.LoginSite, user, ct: ct);

        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim("picture", user.PictureUrl ?? "")
        }, AuthSchemes.Site);
        await http.SignInAsync(AuthSchemes.Site, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30) });
        return Results.Redirect(back);
    }

    /// <summary>Cria ou atualiza o usuário a partir das claims do Google (sub, e-mail, nome, foto).</summary>
    private static async Task<User?> UpsertUserAsync(ClaimsPrincipal google, AppDbContext db, CancellationToken ct)
    {
        var sub = google.FindFirstValue(ClaimTypes.NameIdentifier);
        var email = google.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrEmpty(sub) || string.IsNullOrEmpty(email)) return null;
        var name = google.FindFirstValue(ClaimTypes.Name) ?? email.Split('@')[0];
        var picture = google.FindFirstValue("picture");

        var user = await db.Users.FirstOrDefaultAsync(u => u.GoogleSubject == sub, ct);
        if (user is null)
        {
            user = new User { GoogleSubject = sub };
            db.Users.Add(user);
        }
        user.Email = email;
        user.Name = name;
        user.PictureUrl = picture;
        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return user;
    }

    public static async Task<User?> FindUserAsync(ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        return Guid.TryParse(id, out var guid) ? await db.Users.FindAsync([guid], ct) : null;
    }

    private static string? ClientOf(HttpContext http)
    {
        var ua = http.Request.Headers.UserAgent.ToString();
        return string.IsNullOrEmpty(ua) ? null : ua;
    }

    private static IResult NotConfigured(string what) =>
        Results.Json(new ApiError("login_indisponivel", $"O login ainda não está configurado neste servidor ({what})."),
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
