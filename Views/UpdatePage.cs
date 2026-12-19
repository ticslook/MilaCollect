using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>
/// Aviso de versão nova do app (tela cheia): o que mudou, tamanho, aviso de dados móveis, download com progresso e
/// instalador do Android. Obrigatória (abaixo de Site__ApkMinimoObrigatorio): sem "Depois" e o voltar não fecha.
/// </summary>
public class UpdatePage : ContentPage
{
    private static bool _open;

    private readonly AppLatestInfo _info;
    private readonly bool _mandatory;
    private readonly ProgressBar _progress = new() { Progress = 0, IsVisible = false };
    private readonly Label _progressLabel = new() { IsVisible = false, FontSize = 14 };
    private readonly Label _error = new() { IsVisible = false, FontSize = 14 };
    private readonly Button _update = new() { Text = "Atualizar agora" };
    private readonly Button _later = new() { Text = "Depois" };
    private CancellationTokenSource? _cts;
    private string? _apk;

    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    /// <summary>Mostra o aviso (uma vez de cada vez).</summary>
    public static async Task ShowAsync(AppLatestInfo info)
    {
        if (_open || Shell.Current is null) return;
        _open = true;
        await Shell.Current.Navigation.PushAsync(new UpdatePage(info));
    }

    private UpdatePage(AppLatestInfo info)
    {
        _info = info;
        _mandatory = info.IsMandatoryFor(AppUpdater.CurrentCode);
        BackgroundColor = R("Surface");
        // Página comum (não modal): as folhas do app (Sheets) aparecem por cima dela.
        Shell.SetNavBarIsVisible(this, false);

        _update.Style = S("PrimaryButton");
        _later.Style = S("SoftButton");
        _progress.ProgressColor = R("Green700");
        _progressLabel.TextColor = R("TextMuted");
        _error.TextColor = R("Danger");
        _update.Clicked += async (_, _) => await UpdateAsync();
        _later.Clicked += async (_, _) => await CloseAsync();
        _later.IsVisible = !_mandatory;

        var body = new VerticalStackLayout { Spacing = 16, Padding = new Thickness(24, 40, 24, 28) };
        body.Children.Add(new Border
        {
            Style = S("IconBadge"),
            HorizontalOptions = LayoutOptions.Start,
            Content = new Microsoft.Maui.Controls.Shapes.Path { Data = Icons.SystemUpdate, Style = S("Icon") }
        });
        var name = string.IsNullOrWhiteSpace(info.VersionName) ? "" : $" {info.VersionName}";
        body.Children.Add(new Label { Text = $"Nova versão{name} do MilaCollect", Style = S("PageTitle"), FontSize = 24 });
        var sub = $"Você está com a versão {AppInfo.Current.VersionString}.";
        if (!string.IsNullOrWhiteSpace(info.Size)) sub += $" Download: {info.Size}.";
        body.Children.Add(new Label { Text = sub, Style = S("Muted"), FontSize = 15 });

        if (_mandatory)
            body.Children.Add(Notice("Esta atualização é necessária para continuar usando o app com o servidor. " +
                                     "As pesquisas e respostas deste aparelho continuam salvas."));

        if (info.Notes is { Length: > 0 } notes)
        {
            var card = new VerticalStackLayout { Spacing = 8 };
            card.Children.Add(new Label { Text = "O que mudou", Style = S("CardTitle") });
            foreach (var n in notes)
                card.Children.Add(new Label { Text = "•  " + n, FontSize = 15, TextColor = R("TextDark"), LineHeight = 1.15 });
            body.Children.Add(new Border { Style = S("Card"), Content = card });
        }

        body.Children.Add(new Label
        {
            Text = "Suas pesquisas, respostas, fotos e áudios continuam no aparelho. O Android vai pedir para confirmar a instalação.",
            Style = S("Muted"), FontSize = 14
        });
        if (AppUpdater.OnMobileData)
            body.Children.Add(Notice($"Você está nos dados móveis: o download usa cerca de {info.Size ?? "40 MB"}. " +
                                     "Se preferir, atualize depois, no Wi-Fi."));

        body.Children.Add(_progress);
        body.Children.Add(_progressLabel);
        body.Children.Add(_error);
        body.Children.Add(_update);
        body.Children.Add(_later);

        body.SizeChanged += (_, _) => Layouts.CenterContent(body, 24);
        Content = new ScrollView { Content = body };
    }

    private static Border Notice(string text) => new()
    {
        StrokeThickness = 0,
        BackgroundColor = R("Green100"),
        StrokeShape = new RoundRectangle { CornerRadius = 14 },
        Padding = new Thickness(14, 12),
        Content = new Label { Text = text, FontSize = 14, TextColor = R("TextDark"), LineHeight = 1.15 }
    };

    private async Task UpdateAsync()
    {
        _error.IsVisible = false;
        try
        {
            if (_apk is null)
            {
                _update.IsEnabled = false;
                _update.Text = "Baixando…";
                _progress.IsVisible = _progressLabel.IsVisible = true;
                _progressLabel.Text = "Baixando a atualização…";
                _cts = new CancellationTokenSource();
                var progress = new Progress<double>(p =>
                {
                    if (_apk is not null) return;
                    if (p < 0) { _progressLabel.Text = "Baixando a atualização…"; return; }
                    _progress.Progress = p;
                    _progressLabel.Text = $"Baixando… {p:P0}";
                });
                _apk = await AppUpdater.DownloadAsync(_info, progress, _cts.Token);
                _progressLabel.Text = "Download concluído.";
            }

            if (!AppUpdater.CanInstall)
            {
                _update.IsEnabled = true;
                _update.Text = "Instalar";
                var ok = await Sheets.ConfirmAsync("Permitir a instalação",
                    "Na primeira vez, o Android pede permissão para o MilaCollect instalar a atualização.\n\n" +
                    "Na tela que vai abrir, ligue \"Permitir desta fonte\", volte para o app e toque em Instalar.",
                    "Abrir configurações", "Agora não", icon: Icons.Settings);
                if (ok) AppUpdater.OpenInstallPermissionSettings();
                return;
            }

            AppUpdater.LaunchInstaller(_apk);
            _update.IsEnabled = true;
            _update.Text = "Instalar";
            _progressLabel.Text = "Confirme na tela do Android (Atualizar). Se o Play Protect perguntar, toque em "
                + "\"Mais detalhes\" e \"Instalar sem verificar\" (o app ainda não está na Play Store). "
                + "Se a tela fechou sem querer, toque em Instalar.";
        }
        catch (OperationCanceledException)
        {
            ResetButton();
        }
        catch (Exception ex)
        {
            ResetButton();
            _error.Text = ex is UpdateException ? ex.Message
                : Connectivity.Current.NetworkAccess != NetworkAccess.Internet
                    ? "A internet caiu durante o download. Tente de novo quando a conexão voltar."
                    : $"Não foi possível atualizar: {ex.Message}";
            _error.IsVisible = true;
        }
    }

    private void ResetButton()
    {
        _update.IsEnabled = true;
        _update.Text = _apk is null ? "Tentar de novo" : "Instalar";
        _progress.IsVisible = _progressLabel.IsVisible = _apk is not null;
    }

    private async Task CloseAsync()
    {
        _cts?.Cancel();
        _open = false;
        await Navigation.PopAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        if (!_mandatory) _ = CloseAsync();
        return true;
    }
}
