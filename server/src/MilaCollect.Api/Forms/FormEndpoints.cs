using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Storage;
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
            Run(p, s, me => s.ListForUserAsync(me.Id, ct, publishedOnly: true), ct));

        api.MapPost("/forms/publish", (PublishRequest body, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.PublishAsync(me, body, ct), ct)).RequireRateLimiting(ApiSetup.AccountRateLimit);

        api.MapGet("/forms/{id:guid}", (Guid id, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.DownloadAsync(id, me.Id, ct), ct));

        // Só o dono: vai para a lixeira (30 dias; restaurar ou apagar de vez pelo site).
        api.MapDelete("/forms/{id:guid}", (Guid id, ClaimsPrincipal p, FormService s, FormTrash trash, CancellationToken ct) =>
            Run(p, s, async me => { await trash.MoveToTrashAsync(id, me.Id, ct); return true; }, ct));

        api.MapPost("/forms/versions", (FormVersionsRequest body, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.VersionsAsync(me.Id, body.Ids ?? new(), ct), ct));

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
            }, ct)).RequireRateLimiting(ApiSetup.AccountRateLimit);

        api.MapDelete("/forms/{id:guid}/members/{userId:guid}", (Guid id, Guid userId, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, async me => { await s.RemoveMemberAsync(id, userId, me.Id, ct); return true; }, ct));

        api.MapGet("/invites/{code}", (string code, ClaimsPrincipal p, FormService s, HttpContext http, CancellationToken ct) =>
            Run(p, s, me => s.InviteInfoAsync(code, BaseUrl(http), me.Email, ct), ct)).RequireRateLimiting(ApiSetup.AccountRateLimit);

        api.MapPost("/invites/{code}/accept", (string code, ClaimsPrincipal p, FormService s, CancellationToken ct) =>
            Run(p, s, me => s.AcceptInviteAsync(code, me, ct), ct)).RequireRateLimiting(ApiSetup.AccountRateLimit);

        // ----- Site (cookie): exportar e abrir fotos/áudios -----
        app.MapGet("/pesquisas/{id:guid}/exportar", async (Guid id, string? formato, string? valores, string? de, string? ate,
            string? entrevistador, string? origem, ClaimsPrincipal p, ResponseService rs, FormService s, HttpContext http, CancellationToken ct) =>
        {
            var me = await AuthEndpoints.FindUserAsync(p, s.Db, ct);
            if (me is null) return Results.Redirect($"/entrar?ReturnUrl={Uri.EscapeDataString(http.Request.Path + http.Request.QueryString)}");
            try
            {
                var file = await rs.ExportAsync(id, me.Id, SiteFilters.Parse(de, ate, entrevistador, origem), csv: formato == "csv",
                    useLabels: valores != "codigos", BaseUrl(http), ct);
                return Results.File(file.Content, file.ContentType, file.FileName);
            }
            catch (FormException ex) { return Results.Text(ex.Message, "text/plain; charset=utf-8", statusCode: ex.Status); }
        }).RequireAuthorization(ApiSetup.ApiPolicy).ExcludeFromDescription();

        // .milacollect da pesquisa (versão publicada; ?rascunho=1 = o rascunho do editor, para dono/editor).
        app.MapGet("/pesquisas/{id:guid}/questionario", async (Guid id, string? rascunho, ClaimsPrincipal p, FormEditorService editor,
            FormService s, HttpContext http, CancellationToken ct) =>
        {
            var me = await AuthEndpoints.FindUserAsync(p, s.Db, ct);
            if (me is null) return Results.Redirect($"/entrar?ReturnUrl={Uri.EscapeDataString(http.Request.Path + http.Request.QueryString)}");
            try
            {
                var (json, name) = await editor.ExportAsync(id, me.Id, draft: rascunho == "1", ct);
                return Results.File(System.Text.Encoding.UTF8.GetBytes(json), "application/octet-stream", name);
            }
            catch (FormException ex) { return Results.Text(ex.Message, "text/plain; charset=utf-8", statusCode: ex.Status); }
        }).RequireAuthorization(ApiSetup.ApiPolicy).ExcludeFromDescription();

        app.MapGet("/midia/{uid:guid}/{arquivo}", async (Guid uid, string arquivo, bool? baixar, ClaimsPrincipal p, ResponseService rs,
            FormService s, IMediaStorage storage, CancellationToken ct) =>
        {
            var me = await AuthEndpoints.FindUserAsync(p, s.Db, ct);
            if (me is null) return Results.Unauthorized();
            var media = await rs.MediaAsync(uid, arquivo, me.Id, ct);
            if (media is null) return Results.NotFound();
            if (media.UploadedAt is null) return Results.Text("Este arquivo ainda não chegou ao servidor.", "text/plain; charset=utf-8", statusCode: 404);
            if (!storage.IsConfigured) return Results.Text("Armazenamento indisponível.", "text/plain; charset=utf-8", statusCode: 503);
            return Results.Redirect(storage.GetDownloadUrl(media.ObjectKey, baixar == true ? media.FileName : null, TimeSpan.FromMinutes(10)));
        }).RequireAuthorization(ApiSetup.ApiPolicy).ExcludeFromDescription();

        // Pesquisas públicas: sem login.
        app.MapGet("/api/forms/public", async (string? busca, FormService s, CancellationToken ct) =>
            Results.Ok(await s.ListPublicAsync(busca, ct)));

        // ----- Responder por link (anônimo) -----
        var pub = app.MapGroup("/api/public/{slug}").RequireRateLimiting(PublicRateLimit).DisableAntiforgery();

        pub.MapPost("/responses", async (string slug, PublicSubmitRequest body, PublicLinkService links, CancellationToken ct) =>
        {
            try { return Results.Ok(await links.SubmitAsync(slug, body, ct)); }
            catch (FormException ex) { return Error(ex); }
        }).WithMetadata(new RequestSizeLimitAttribute(PublicLinkService.MaxSubmitBytes));

        pub.MapPost("/responses/{uid:guid}/media", async (string slug, Guid uid, string name, HttpContext http, PublicLinkService links,
            CancellationToken ct) =>
        {
            // Tudo o que dá para conferir sem ler o corpo vem primeiro: foto esperada, tipo e tamanho declarado.
            var length = http.Request.ContentLength ?? 0;
            var contentType = http.Request.ContentType ?? "";
            MediaFile media;
            try { media = await links.PrepareUploadAsync(slug, uid, name, length, contentType, ct); }
            catch (FormException ex) { return Error(ex); }

            // Poucos envios de foto ao mesmo tempo no servidor inteiro: cada um ocupa até 15 MB de memória.
            if (!await PublicUploadSlots.WaitAsync(TimeSpan.FromSeconds(20), ct))
                return Error(new FormException("ocupado", "Servidor ocupado. Tente enviar a foto de novo em instantes.",
                    StatusCodes.Status503ServiceUnavailable));
            try
            {
                if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = length;
                // Copia para a memória: o SDK do S3 precisa do tamanho e de um fluxo que possa reler.
                using var buffer = new MemoryStream((int)length);
                await http.Request.Body.CopyToAsync(buffer, ct);
                if (buffer.Length != length) return Error(new FormException("arquivo_incompleto", "A foto não chegou inteira. Tente de novo."));
                buffer.Position = 0;
                await links.UploadAsync(media, buffer, contentType, ct);
                return Results.NoContent();
            }
            catch (FormException ex) { return Error(ex); }
            catch (BadHttpRequestException) { return Error(new FormException("arquivo_grande", "A foto é grande demais.")); }
            finally { PublicUploadSlots.Release(); }
        }).WithMetadata(new RequestSizeLimitAttribute(PublicLinkService.MaxPhotoBytes));
    }

    /// <summary>Envios de foto do link público processados ao mesmo tempo (memória do plano gratuito do Render).</summary>
    private static readonly SemaphoreSlim PublicUploadSlots = new(4, 4);

    /// <summary>Endereço usado nos links compartilhados (convite, link público, planilha): o principal
    /// (Site__CanonicalHost) quando configurado; senão o endereço por onde a requisição chegou.</summary>
    public static string BaseUrl(HttpContext http)
    {
        var principal = http.RequestServices.GetService<IConfiguration>()?["Site:CanonicalHost"]?.Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(principal))
            return principal.Contains("://") ? principal : $"https://{principal}";
        return $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
    }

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

/// <summary>Filtros vindos da URL do painel (de/ate = aaaa-mm-dd; origem = app|link).</summary>
public static class SiteFilters
{
    public static ResponseFilter Parse(string? de, string? ate, string? entrevistador, string? origem) => new(
        DateOnly.TryParse(de, System.Globalization.CultureInfo.InvariantCulture, out var d1) ? d1 : null,
        DateOnly.TryParse(ate, System.Globalization.CultureInfo.InvariantCulture, out var d2) ? d2 : null,
        string.IsNullOrWhiteSpace(entrevistador) ? null : entrevistador,
        origem switch { "app" => ResponseSource.App, "link" => ResponseSource.Link, _ => null });
}
