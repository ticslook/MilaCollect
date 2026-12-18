using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Shared;

namespace MilaCollect.Api.Forms;

/// <summary>
/// Rotas do app (pesquisas, equipe, convites) e do link público (anônimas, com limite por IP).
/// As regras ficam nos serviços (FormService, PublicLinkService), os mesmos usados pelas páginas do site.
/// </summary>
public static class FormEndpoints
{
    public const string PublicRateLimit = "link-publico";

    public static void MapFormEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(ApiSetup.ApiPolicy);

        api.MapGet("/forms", (ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.ListForUserAsync(me.Id, ct), ct));

        api.MapPost("/forms/publish", (PublishRequest body, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.PublishAsync(me, body, ct), ct));

        api.MapGet("/forms/{id:guid}", (Guid id, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.DownloadAsync(id, me.Id, ct), ct));

        api.MapGet("/forms/code/{code}", (string code, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.FindByCodeAsync(code, me.Id, ct), ct));

        api.MapGet("/forms/{id:guid}/members", (Guid id, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.MembersAsync(id, me.Id, ct), ct));

        api.MapPost("/forms/{id:guid}/invites", (Guid id, CreateInviteRequest body, ClaimsPrincipal p, FormService s, HttpContext http,
            CancellationToken ct) =>
            Run(p, s, async me =>
            {
                var invite = await s.CreateInviteAsync(id, me.Id, body.Email, body.Role, ct);
                return await s.InviteInfoAsync(invite.Code, BaseUrl(http), null, ct);
            }, ct));

        api.MapDelete("/forms/{id:guid}/members/{userId:guid}", (Guid id, Guid userId, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, async me => { await s.RemoveMemberAsync(id, userId, me.Id, ct); return true; }, ct));

        api.MapGet("/invites/{code}", (string code, ClaimsPrincipal p, FormService s, HttpContext http, CancellationToken ct) =>
            Run(p, s, me => s.InviteInfoAsync(code, BaseUrl(http), me.Email, ct), ct));

        api.MapPost("/invites/{code}/accept", (string code, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.AcceptInviteAsync(code, me, ct), ct));

        // Pesquisas públicas: sem login.
        app.MapGet("/api/forms/public", async (string? busca, FormService s, CancellationToken ct) =>
            Results.Ok(await s.ListPublicAsync(busca, ct)));

        // ----- Responder por link (anônimo) -----
        var pub = app.MapGroup("/api/public/{slug}").RequireRateLimiting(PublicRateLimit).DisableAntiforgery();

        pub.MapPost("/responses", async (string slug, PublicSubmitRequest body, PublicLinkService links, CancellationToken ct) =>
        {
            try { return Results.Ok(await links.SubmitAsync(slug, body, ct)); }
            catch (FormException ex) { return Error(ex); }
        });

        pub.MapPost("/responses/{uid:guid}/media", async (string slug, Guid uid, string name, HttpContext http, PublicLinkService links,
            CancellationToken ct) =>
        {
            var length = http.Request.ContentLength ?? 0;
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = PublicLinkService.MaxPhotoBytes;
            try
            {
                // Copia para a memória: o SDK do S3 precisa do tamanho e de um fluxo que possa reler.
                using var buffer = new MemoryStream((int)Math.Min(length, PublicLinkService.MaxPhotoBytes));
                await http.Request.Body.CopyToAsync(buffer, ct);
                buffer.Position = 0;
                await links.UploadAsync(slug, uid, name, buffer, buffer.Length, http.Request.ContentType ?? "", ct);
                return Results.NoContent();
            }
            catch (FormException ex) { return Error(ex); }
            catch (BadHttpRequestException) { return Error(new FormException("arquivo_grande", "A foto é grande demais.")); }
        });
    }

    public static string BaseUrl(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";

    public static IResult Error(FormException ex) => Results.Json(new ApiError(ex.Code, ex.Message), statusCode: ex.Status);

    private static async Task<IResult> Run<T>(ClaimsPrincipal principal, FormService s, Func<User, Task<T>> action, CancellationToken ct)
    {
        var me = await AuthEndpoints.FindUserAsync(principal, s.Db, ct);
        if (me is null) return Results.Unauthorized();
        try
        {
            var result = await action(me);
            return result is bool ? Results.NoContent() : Results.Ok(result);
        }
        catch (FormException ex)
        {
            return Error(ex);
        }
    }
}
