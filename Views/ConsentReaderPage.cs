using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Resources.Styles;

namespace MilaCollect.Views;

/// <summary>
/// Leitura do termo em tela cheia, com rolagem. Devolve true se o texto foi lido até o fim
/// (rolou até embaixo, ou o texto cabe inteiro na tela).
/// </summary>
public class ConsentReaderPage : ContentPage
{
    private readonly TaskCompletionSource<bool> _tcs = new();
    private readonly ScrollView _scroll;
    private readonly Label _hint;
    private readonly Button _close;
    private readonly bool _requireFullRead;
    private bool _reachedEnd;

    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    public static async Task<bool> ShowAsync(string title, string? text, bool requireFullRead, bool alreadyRead = false)
    {
        var page = new ConsentReaderPage(title, text, requireFullRead, alreadyRead);
        var nav = Shell.Current?.Navigation ?? Application.Current?.Windows.FirstOrDefault()?.Page?.Navigation;
        if (nav is null) return false;
        await nav.PushModalAsync(page, true);
        return await page._tcs.Task;
    }

    private ConsentReaderPage(string title, string? text, bool requireFullRead, bool alreadyRead)
    {
        _requireFullRead = requireFullRead;
        _reachedEnd = alreadyRead;
        BackgroundColor = R("Surface");
        Shell.SetNavBarIsVisible(this, false);

        // Cabeçalho verde com fechar.
        var header = new Grid
        {
            BackgroundColor = R("Green800"),
            Padding = new Thickness(18, 18, 8, 16),
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) }
        };
        header.Add(new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = "Termo de consentimento", FontSize = 12, TextColor = R("Green300") },
                new Label { Text = title, FontSize = 19, FontFamily = "OpenSansSemibold", TextColor = Colors.White, MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation }
            }
        }, 0, 0);
        var closeIcon = new Border
        {
            Style = S("IconButton"),
            Content = new Microsoft.Maui.Controls.Shapes.Path { Data = Icons.Close, Style = S("Icon"), Fill = new SolidColorBrush(Colors.White) }
        };
        var closeTap = new TapGestureRecognizer();
        closeTap.Tapped += async (_, _) => await CloseAsync();
        closeIcon.GestureRecognizers.Add(closeTap);
        header.Add(closeIcon, 1, 0);

        var body = new Border
        {
            Style = S("Card"),
            Padding = new Thickness(20, 18),
            Content = MarkdownLite.Render(string.IsNullOrWhiteSpace(text) ? "(O termo ainda não tem texto.)" : text)
        };
        var content = new VerticalStackLayout { Padding = new Thickness(16, 16, 16, 24), Children = { body } };
        content.SizeChanged += (_, _) => Layouts.CenterContent(content, 16);
        _scroll = new ScrollView { Content = content };
        _scroll.Scrolled += (_, _) => CheckEnd();
        _scroll.SizeChanged += (_, _) => CheckEnd();
        content.SizeChanged += (_, _) => CheckEnd();

        _hint = new Label { FontSize = 13, TextColor = R("TextMuted"), HorizontalTextAlignment = TextAlignment.Center };
        _close = new Button { Text = "Voltar ao questionário", Style = S("PrimaryButton") };
        _close.Clicked += async (_, _) => await CloseAsync();
        var footer = new VerticalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(16, 10, 16, 16),
            BackgroundColor = Colors.White,
            Children = { _hint, _close }
        };

        var root = new Grid { RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) } };
        root.Add(header, 0, 0);
        root.Add(_scroll, 0, 1);
        root.Add(footer, 0, 2);
        Content = root;
        UpdateHint();
    }

    private void CheckEnd()
    {
        if (_reachedEnd || _scroll.ContentSize.Height <= 0 || _scroll.Height <= 0) return;
        if (_scroll.ScrollY + _scroll.Height >= _scroll.ContentSize.Height - 32)
        {
            _reachedEnd = true;
            UpdateHint();
        }
    }

    private void UpdateHint()
    {
        if (!_requireFullRead)
        {
            _hint.IsVisible = false;
            return;
        }
        _hint.IsVisible = true;
        _hint.Text = _reachedEnd
            ? "Leitura concluída. O aceite já pode ser marcado."
            : "Role até o fim do termo para liberar o \"Li e concordo\".";
        _hint.TextColor = _reachedEnd ? R("Green700") : R("TextMuted");
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CloseAsync();
        return true;
    }

    private async Task CloseAsync()
    {
        if (_tcs.Task.IsCompleted) return;
        _tcs.TrySetResult(_reachedEnd);
        await Navigation.PopModalAsync(true);
    }
}
