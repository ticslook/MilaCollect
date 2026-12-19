using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MilaCollect.Api;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Dashboard;
using MilaCollect.Api.Forms;

namespace MilaCollect.Web.Components.Painel;

/// <summary>
/// Painel em tempo real (Blazor Server, como o editor). Só dono e editores. Recarrega quando o
/// <see cref="DashboardNotifier"/> avisa que a pesquisa recebeu respostas (sync do app ou link público), com uma
/// espera de 2 s para juntar avisos seguidos. Não consulta o banco em intervalos.
/// </summary>
public partial class PesquisaPainel : ComponentBase, IDisposable
{
    public const int DebounceMs = 2000;

    [Parameter] public Guid Id { get; set; }

    [Inject] private IServiceScopeFactory Scopes { get; set; } = default!;
    [Inject] private AuthenticationStateProvider Auth { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private DashboardNotifier Notifier { get; set; } = default!;
    [Inject] private ILogger<PesquisaPainel> Log { get; set; } = default!;

    private Guid userId;
    private DashboardView? view;
    private string? problema;
    private bool atualizando;
    private IDisposable? assinatura;
    private Timer? espera;
    private readonly SemaphoreSlim carregando = new(1, 1);

    private DateOnly? de, ate;
    private string aparelho = "";
    private string versao = "";

    private bool Filtrando => de is not null || ate is not null || aparelho != "" || versao != "";

    private DashboardFilter Filtro => new(de, ate, aparelho == "" ? null : aparelho, int.TryParse(versao, out var v) ? v : null);

    protected override async Task OnInitializedAsync()
    {
        // Pré-renderização (resposta HTML imediata): só o esqueleto. Os dados vêm quando a conexão interativa abre,
        // sem consultar o banco duas vezes.
        if (!RendererInfo.IsInteractive) return;
        var state = await Auth.GetAuthenticationStateAsync();
        if (state.User.UserId() is not Guid uid)
        {
            Nav.NavigateTo($"/entrar?ReturnUrl={Uri.EscapeDataString($"/pesquisas/{Id}/painel")}", forceLoad: true);
            return;
        }
        userId = uid;
        espera = new Timer(_ => InvokeAsync(AoVivoAsync));
        await CarregarAsync();
        // Cada aviso (re)inicia a espera: vários envios seguidos viram uma recarga só.
        if (view is not null)
            assinatura = Notifier.Subscribe(Id, () => espera?.Change(DebounceMs, Timeout.Infinite));
    }

    private async Task AoVivoAsync()
    {
        atualizando = true;
        StateHasChanged();
        await CarregarAsync();
    }

    private Task FiltrarAsync() => CarregarAsync();

    private Task LimparAsync()
    {
        de = ate = null;
        aparelho = versao = "";
        return CarregarAsync();
    }

    private async Task CarregarAsync()
    {
        await carregando.WaitAsync();
        try
        {
            await using var scope = Scopes.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<DashboardService>();
            view = await service.LoadAsync(Id, userId, Filtro);
            problema = null;
        }
        catch (FormException ex)
        {
            problema = ex.Message;
            view = null;
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Falha ao carregar o painel da pesquisa {FormId}", Id);
            if (view is null) problema = "Não foi possível carregar o painel agora. Tente de novo em instantes.";
        }
        finally
        {
            atualizando = false;
            carregando.Release();
        }
        StateHasChanged();
    }

    /// <summary>Filtros em texto, para o cabeçalho do PDF.</summary>
    private string DescricaoFiltros(DashboardData d)
    {
        if (!Filtrando) return "nenhum (todas as respostas)";
        var partes = new List<string>();
        if (de is not null && ate is not null) partes.Add($"de {de:dd/MM/yyyy} a {ate:dd/MM/yyyy}");
        else if (de is not null) partes.Add($"a partir de {de:dd/MM/yyyy}");
        else if (ate is not null) partes.Add($"até {ate:dd/MM/yyyy}");
        if (aparelho != "") partes.Add($"aparelho {aparelho}");
        if (versao != "") partes.Add($"versão {versao}");
        return string.Join(" · ", partes);
    }

    private static string Hora(DateTime utc) => ResponseService.ToLocal(utc).ToString("HH:mm:ss");

    private string MidiaUrl(DashboardMedia m) => $"/midia/{m.Uid}/{Uri.EscapeDataString(m.File)}";

    /// <summary>Mapas e grades ocupam a largura toda.</summary>
    private static bool Largo(DashboardCard c) =>
        c.Kind is DashboardCardKind.Location or DashboardCardKind.Grid || c.Kind == DashboardCardKind.Timeline && c.Bars.Count > 16
        || c.Kind == DashboardCardKind.Numeric && c.Bars.Count > 10;

    public void Dispose()
    {
        assinatura?.Dispose();
        espera?.Dispose();
    }
}
