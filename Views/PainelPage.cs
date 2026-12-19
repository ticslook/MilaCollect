using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>
/// Painel da pesquisa (o mesmo do site: gráficos, mapa e respostas da equipe em tempo real) dentro do app, para dono e editor.
/// O app pede ao servidor um endereço de uso único (60 s) que entra no site já logado e sem o cabeçalho do site;
/// "Gerar PDF" do painel chama milacollect-imprimir://, que aqui vira a impressão do Android (dá para "Salvar como PDF").
/// </summary>
public class PainelPage : ContentPage
{
    private const string PrintScheme = "milacollect-imprimir:";

    private readonly LocalForm _form;
    private readonly WebView _web = new() { IsVisible = false };
    private readonly VerticalStackLayout _status = new() { Padding = new Thickness(28, 60), Spacing = 14, VerticalOptions = LayoutOptions.Start };
    private bool _loaded;

    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    public static async Task OpenAsync(LocalForm form)
    {
        if (!AuthService.Instance.IsSignedIn)
        {
            await Sheets.AlertAsync("Entre com sua conta", "Para ver o painel, entre com a sua conta Google (Menu → Entrar).", icon: Icons.Login);
            return;
        }
        await Shell.Current.Navigation.PushAsync(new PainelPage(form));
    }

    private PainelPage(LocalForm form)
    {
        _form = form;
        Title = "Painel";
        BackgroundColor = R("Surface");
        _web.Navigating += OnNavigating;
        _web.Navigated += OnNavigated;

        var grid = new Grid();
        grid.Add(_web);
        grid.Add(_status);
        Content = grid;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        ShowStatus(loading: true, "Abrindo o painel…", null);
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            ShowStatus(false, "Sem internet", "O painel mostra as respostas que já chegaram ao servidor, por isso precisa de conexão. " +
                "As respostas deste aparelho continuam na aba Respostas.");
            return;
        }
        if (!Guid.TryParse(_form.ServerId, out var serverId))
        {
            ShowStatus(false, "Pesquisa fora do servidor", "Publique a pesquisa no servidor (menu da pesquisa → Publicar no servidor) para ter o painel.");
            return;
        }
        try
        {
            var url = await ServerFormsService.PanelUrlAsync(serverId);
            _web.Source = new UrlWebViewSource { Url = url };
        }
        catch (ServerFormsException ex)
        {
            ShowStatus(false, "Não foi possível abrir o painel", ex.Message);
        }
    }

    private void OnNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (!e.Url.StartsWith(PrintScheme, StringComparison.OrdinalIgnoreCase)) return;
        e.Cancel = true;
        Print();
    }

    private void OnNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Url.StartsWith(PrintScheme, StringComparison.OrdinalIgnoreCase)) return;
        if (e.Result == WebNavigationResult.Success)
        {
            _status.IsVisible = false;
            _web.IsVisible = true;
            return;
        }
        _web.IsVisible = false;
        ShowStatus(false, "Não foi possível abrir o painel",
            "A conexão falhou no meio do caminho. Confira a internet e tente de novo.");
    }

    private void Print()
    {
#if ANDROID
        try
        {
            if (_web.Handler?.PlatformView is not Android.Webkit.WebView native || Platform.CurrentActivity is not { } activity) return;
            var manager = (Android.Print.PrintManager?)activity.GetSystemService(Android.Content.Context.PrintService);
            var name = $"Painel - {_form.Title}";
            manager?.Print(name, native.CreatePrintDocumentAdapter(name), null);
        }
        catch (Exception ex)
        {
            _ = Sheets.AlertAsync("Não foi possível gerar o PDF", ex.Message, icon: Icons.Warning);
        }
#endif
    }

    private void ShowStatus(bool loading, string title, string? text)
    {
        _status.Children.Clear();
        _status.IsVisible = true;
        if (loading)
            _status.Children.Add(new ActivityIndicator { IsRunning = true, Color = R("Green700") });
        _status.Children.Add(new Label { Text = title, Style = S("CardTitle"), HorizontalTextAlignment = TextAlignment.Center });
        if (text is not null)
            _status.Children.Add(new Label { Text = text, Style = S("Muted"), HorizontalTextAlignment = TextAlignment.Center });
        if (!loading)
        {
            var retry = new Button { Text = "Tentar de novo", Style = S("PrimaryButton"), Margin = new Thickness(0, 10, 0, 0) };
            retry.Clicked += async (_, _) => { _web.IsVisible = false; await LoadAsync(); };
            _status.Children.Add(retry);
        }
    }
}
