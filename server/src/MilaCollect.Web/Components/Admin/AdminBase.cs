using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;
using MilaCollect.Api.Admin;
using MilaCollect.Api.Forms;
using MilaCollect.Web.Components.Painel;

namespace MilaCollect.Web.Components.Admin;

/// <summary>
/// Base das páginas da administração (SSR estático). O AdminGate (Program.cs) já devolve 404 para quem não é
/// administrador antes de chegar aqui; a página confere de novo pela conta no banco, em toda carga e em toda ação.
/// </summary>
public abstract class AdminBase : PainelBase
{
    [Inject] public AdminService AdminSvc { get; set; } = default!;

    protected bool Permitido { get; private set; }

    protected async Task<bool> AutorizarAsync()
    {
        if (!await LoadUserAsync()) return false;
        Permitido = AdminSvc.IsAdmin(Me);
        if (!Permitido) Http.Response.StatusCode = StatusCodes.Status404NotFound;
        return Permitido;
    }

    /// <summary>Executa uma ação da administração e volta para a mesma página (mesmos filtros) com a mensagem.</summary>
    protected async Task AgirAsync(Func<Task<string>> acao)
    {
        if (!Permitido || Me is null) { Http.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        try { Voltar(ok: await acao()); }
        catch (AdminException ex) { Voltar(erro: ex.Message); }
    }

    protected void Voltar(string? ok = null, string? erro = null)
    {
        var uri = new Uri(Nav.Uri);
        var query = QueryHelpers.ParseQuery(uri.Query)
            .Where(kv => kv.Key is not ("ok" or "erro"))
            .ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString());
        if (ok is not null) query["ok"] = ok;
        if (erro is not null) query["erro"] = erro;
        Nav.NavigateTo(QueryHelpers.AddQueryString(uri.AbsolutePath, query));
    }

    /// <summary>Link para outra página da lista, mantendo os filtros.</summary>
    protected string ComPagina(int pagina)
    {
        var uri = new Uri(Nav.Uri);
        var query = QueryHelpers.ParseQuery(uri.Query)
            .Where(kv => kv.Key is not ("ok" or "erro" or "pagina"))
            .ToDictionary(kv => kv.Key, kv => (string?)kv.Value.ToString());
        if (pagina > 1) query["pagina"] = pagina.ToString();
        return QueryHelpers.AddQueryString(uri.AbsolutePath, query);
    }

    protected static string Data(DateTime? utc) => utc is DateTime d ? ResponseService.ToLocal(d).ToString("dd/MM/yyyy HH:mm") : "—";

    protected static string Tamanho(long bytes) => bytes switch
    {
        <= 0 => "0 MB",
        < 1024 * 1024 => $"{Math.Max(1, bytes / 1024)} KB",
        < 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024).ToString("0.#", PtBr) + " MB",
        _ => (bytes / 1024.0 / 1024 / 1024).ToString("0.##", PtBr) + " GB",
    };

    private static readonly System.Globalization.CultureInfo PtBr = new("pt-BR");
}
