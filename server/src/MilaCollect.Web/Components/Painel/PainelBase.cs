using Microsoft.AspNetCore.Components;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Shared;
using QRCoder;

namespace MilaCollect.Web.Components.Painel;

/// <summary>Base das páginas do painel (SSR estático): pessoa logada, mensagens e utilidades.</summary>
public abstract class PainelBase : ComponentBase
{
    [CascadingParameter] public HttpContext Http { get; set; } = default!;
    [Inject] public FormService Forms { get; set; } = default!;
    [Inject] public NavigationManager Nav { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "ok")] public string? Ok { get; set; }
    [SupplyParameterFromQuery(Name = "erro")] public string? Erro { get; set; }

    protected User? Me { get; private set; }
    protected void SetMe(User? user) => Me = user;
    protected string BaseUrl => FormEndpoints.BaseUrl(Http);
    protected CancellationToken Ct => Http.RequestAborted;

    protected async Task<bool> LoadUserAsync()
    {
        Me = await AuthEndpoints.FindUserAsync(Http.User, Forms.Db, Ct);
        if (Me is null) Nav.NavigateTo($"/entrar?ReturnUrl={Uri.EscapeDataString(Nav.ToBaseRelativePath(Nav.Uri).Insert(0, "/"))}");
        return Me is not null;
    }

    protected string Form(string name) => Http.Request.HasFormContentType ? Http.Request.Form[name].ToString().Trim() : "";

    /// <summary>Volta para a mesma página (Post/Redirect/Get) com uma mensagem.</summary>
    protected void Back(string path, string? ok = null, string? erro = null)
    {
        var q = ok is not null ? $"?ok={Uri.EscapeDataString(ok)}" : erro is not null ? $"?erro={Uri.EscapeDataString(erro)}" : "";
        Nav.NavigateTo(path + q);
    }

    public static string Papel(FormRole? r) => FormService.RoleLabel(r);

    public static string Data(DateTime utc) => ResponseService.ToLocal(utc).ToString("dd/MM/yyyy HH:mm");

    /// <summary>QR code em SVG (sem imagens externas).</summary>
    public static string QrSvg(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(new System.Drawing.Size(220, 220), "#0B2B26", "#FFFFFF", drawQuietZones: true,
            sizingMode: SvgQRCode.SizingMode.ViewBoxAttribute);
    }
}
