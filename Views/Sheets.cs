using Microsoft.Maui.Controls.Shapes;
using Path = Microsoft.Maui.Controls.Shapes.Path;
using IconSet = MilaCollect.Resources.Styles.Icons;

namespace MilaCollect.Views;

/// <summary>Uma opção de folha inferior (menu).</summary>
public class SheetOption
{
    public SheetOption(string key, string title, Geometry? icon = null, string? description = null)
    {
        Key = key;
        Title = title;
        Icon = icon;
        Description = description;
    }

    public string Key { get; }
    public string Title { get; }
    public Geometry? Icon { get; }
    public string? Description { get; init; }

    /// <summary>Ação perigosa (excluir, descartar): texto e ícone em vermelho.</summary>
    public bool Destructive { get; init; }

    /// <summary>Opção atual (ex.: tipo escolhido): fundo verde claro e marca à direita.</summary>
    public bool Selected { get; init; }

    /// <summary>Selo à direita (ex.: "Em breve").</summary>
    public string? Badge { get; init; }

    /// <summary>Título do grupo: opções com grupos diferentes ficam separadas por um título.</summary>
    public string? Group { get; init; }
}

/// <summary>
/// Folhas inferiores e diálogos no visual do app (em vez dos diálogos nativos do Android).
/// São páginas modais transparentes: escurecem a tela e fecham ao tocar fora ou no voltar.
/// </summary>
public static class Sheets
{
    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    private static INavigation? Nav => (Application.Current?.Windows.FirstOrDefault()?.Page as Shell)?.Navigation
                                        ?? Application.Current?.Windows.FirstOrDefault()?.Page?.Navigation;

    /// <summary>Menu de opções. Devolve a Key escolhida ou null (cancelou).</summary>
    public static async Task<string?> ChooseAsync(string title, IEnumerable<SheetOption> options, string? subtitle = null)
    {
        var page = new SheetPage();
        var list = new VerticalStackLayout { Spacing = 2 };
        string? lastGroup = null;
        bool first = true;

        foreach (var opt in options)
        {
            if (opt.Group != lastGroup && opt.Group != null)
            {
                if (!first) list.Children.Add(new BoxView { HeightRequest = 1, Color = R("CardStroke"), Margin = new Thickness(4, 8) });
                list.Children.Add(new Label
                {
                    Text = opt.Group.ToUpperInvariant(),
                    FontSize = 11,
                    FontFamily = "OpenSansSemibold",
                    CharacterSpacing = 0.6,
                    TextColor = R("TextMuted"),
                    Margin = new Thickness(8, first ? 0 : 2, 8, 4)
                });
            }
            else if (opt.Destructive && !first)
            {
                list.Children.Add(new BoxView { HeightRequest = 1, Color = R("CardStroke"), Margin = new Thickness(4, 6) });
            }
            lastGroup = opt.Group;
            first = false;
            list.Children.Add(BuildRow(opt, () => page.Close(opt.Key)));
        }

        page.SetContent(title, subtitle, list, showCancel: true);
        return await page.ShowAsync(Nav);
    }

    /// <summary>Confirmação com dois botões. Devolve true se confirmou.</summary>
    public static async Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Cancelar",
        bool destructive = false, Geometry? icon = null)
    {
        var page = new SheetPage();
        var body = new VerticalStackLayout { Spacing = 18 };

        if (icon != null || destructive)
        {
            body.Children.Add(new Border
            {
                Style = S("IconBadge"),
                BackgroundColor = destructive ? R("DangerSoft") : R("Green100"),
                HorizontalOptions = LayoutOptions.Start,
                Content = new Path
                {
                    Data = icon ?? IconSet.Warning,
                    Style = S("Icon"),
                    Fill = new SolidColorBrush(destructive ? R("Danger") : R("Green700"))
                }
            });
        }
        body.Children.Add(new Label { Text = title, Style = S("SectionTitle"), FontSize = 19 });
        if (!string.IsNullOrWhiteSpace(message))
            body.Children.Add(new Label { Text = message, Style = S("Muted"), FontSize = 15, LineHeight = 1.2 });

        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 12,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var cancelButton = new Button { Text = cancel, Style = S("SoftButton") };
        var acceptButton = new Button { Text = accept, Style = S(destructive ? "DangerButton" : "PrimaryButton") };
        cancelButton.Clicked += (_, _) => page.Close(null);
        acceptButton.Clicked += (_, _) => page.Close("ok");
        buttons.Add(cancelButton, 0, 0);
        buttons.Add(acceptButton, 1, 0);
        body.Children.Add(buttons);

        page.SetContent(null, null, body, showCancel: false);
        return await page.ShowAsync(Nav) == "ok";
    }

    /// <summary>Aviso com um botão só (OK).</summary>
    public static async Task AlertAsync(string title, string message, string ok = "OK", Geometry? icon = null)
    {
        var page = new SheetPage();
        var body = new VerticalStackLayout { Spacing = 18 };
        if (icon != null)
            body.Children.Add(new Border
            {
                Style = S("IconBadge"),
                HorizontalOptions = LayoutOptions.Start,
                Content = new Path { Data = icon, Style = S("Icon") }
            });
        body.Children.Add(new Label { Text = title, Style = S("SectionTitle"), FontSize = 19 });
        if (!string.IsNullOrWhiteSpace(message))
            body.Children.Add(new Label { Text = message, Style = S("Muted"), FontSize = 15, LineHeight = 1.2 });
        var button = new Button { Text = ok, Style = S("PrimaryButton"), Margin = new Thickness(0, 6, 0, 0) };
        button.Clicked += (_, _) => page.Close("ok");
        body.Children.Add(button);
        page.SetContent(null, null, body, showCancel: false);
        await page.ShowAsync(Nav);
    }

    /// <summary>Pede um texto curto (ex.: nome do bloco). Devolve null se cancelou.</summary>
    public static async Task<string?> PromptAsync(string title, string? message, string accept,
        string? initialValue = null, string? placeholder = null, int maxLength = 120)
    {
        var page = new SheetPage();
        var body = new VerticalStackLayout { Spacing = 14 };
        body.Children.Add(new Label { Text = title, Style = S("SectionTitle"), FontSize = 19 });
        if (!string.IsNullOrWhiteSpace(message))
            body.Children.Add(new Label { Text = message, Style = S("Muted"), FontSize = 14 });

        var entry = new Entry
        {
            Text = initialValue ?? "",
            Placeholder = placeholder,
            MaxLength = maxLength,
            TextColor = R("TextDark"),
            FontSize = 16
        };
        body.Children.Add(new Border
        {
            BackgroundColor = R("Surface"),
            Stroke = R("CardStroke"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(12, 2),
            Content = entry
        });

        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 12,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var cancelButton = new Button { Text = "Cancelar", Style = S("SoftButton") };
        var acceptButton = new Button { Text = accept, Style = S("PrimaryButton") };
        cancelButton.Clicked += (_, _) => page.Close(null);
        acceptButton.Clicked += (_, _) => page.Close("ok");
        entry.Completed += (_, _) => page.Close("ok");
        buttons.Add(cancelButton, 0, 0);
        buttons.Add(acceptButton, 1, 0);
        body.Children.Add(buttons);

        page.SetContent(null, null, body, showCancel: false);
        page.Shown += (_, _) => entry.Focus();
        return await page.ShowAsync(Nav) == "ok" ? entry.Text?.Trim() ?? "" : null;
    }

    /// <summary>Altura da tela em unidades do MAUI.</summary>
    private static double ScreenHeight()
    {
        var info = DeviceDisplay.Current.MainDisplayInfo;
        return info.Height / Math.Max(1, info.Density);
    }

    /// <summary>Texto sem acentos e em minúsculas, para buscas.</summary>
    public static string Fold(string? s) => MilaCollect.Models.Slug.Fold(s);

    private sealed record PickItem(string Key, string Title, string Folded, bool Selected);

    /// <summary>
    /// Lista longa com campo "Pesquisar" (ignora acentos e maiúsculas) e rolagem virtualizada (milhares de itens).
    /// Devolve a Key escolhida, "" para "Limpar resposta" (se allowClear) ou null (cancelou).
    /// </summary>
    public static async Task<string?> PickAsync(string title, IReadOnlyList<SheetOption> options, string? current = null,
        bool allowClear = false, string? subtitle = null, bool readOnly = false)
    {
        var page = new SheetPage();
        var all = options.Select(o => new PickItem(o.Key, o.Title, Fold(o.Title), o.Key == current)).ToList();

        var entry = new Entry { Placeholder = "Pesquisar", TextColor = R("TextDark"), FontSize = 16, ClearButtonVisibility = ClearButtonVisibility.WhileEditing };
        var searchGrid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 8 };
        searchGrid.Add(new Path { Data = IconSet.Search, Style = S("Icon"), WidthRequest = 20, HeightRequest = 20, Fill = new SolidColorBrush(R("TextMuted")) }, 0, 0);
        searchGrid.Add(entry, 1, 0);
        var search = new Border
        {
            BackgroundColor = R("Surface"),
            Stroke = R("CardStroke"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(12, 0),
            Content = searchGrid
        };
        var count = new Label { FontSize = 12, TextColor = R("TextMuted"), Margin = new Thickness(6, 0) };

        var list = new CollectionView
        {
            SelectionMode = readOnly ? SelectionMode.None : SelectionMode.Single,
            HeightRequest = ScreenHeight() * 0.5,
            ItemTemplate = new DataTemplate(() =>
            {
                var label = new Label { FontSize = 15, TextColor = R("TextDark"), VerticalOptions = LayoutOptions.Center };
                label.SetBinding(Label.TextProperty, nameof(PickItem.Title));
                var check = new Path { Data = IconSet.Check, Style = S("Icon"), WidthRequest = 18, HeightRequest = 18 };
                check.SetBinding(VisualElement.IsVisibleProperty, nameof(PickItem.Selected));
                var grid = new Grid
                {
                    ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
                    Padding = new Thickness(12, 13),
                    ColumnSpacing = 8
                };
                grid.Add(label, 0, 0);
                grid.Add(check, 1, 0);
                var row = new VerticalStackLayout { Children = { grid, new BoxView { HeightRequest = 1, Color = R("CardStroke") } } };
                return row;
            }),
            EmptyView = new Label { Text = "Nenhuma opção encontrada.", Style = S("Muted"), Margin = new Thickness(12, 16) }
        };

        void Apply(string? text)
        {
            var q = Fold(text?.Trim());
            var filtered = q.Length == 0 ? all : all.Where(i => i.Folded.Contains(q)).ToList();
            list.ItemsSource = filtered;
            count.Text = filtered.Count == all.Count ? $"{all.Count:N0} opções".Replace(",", ".")
                : $"{filtered.Count:N0} de {all.Count:N0}".Replace(",", ".");
        }
        Apply(null);
        entry.TextChanged += (_, e) => Apply(e.NewTextValue);
        // Fecha o teclado antes de fechar a folha (senão ele continua aberto sobre o questionário).
        async void CloseWith(string? key)
        {
            try
            {
                if (entry.IsSoftInputShowing()) await entry.HideSoftInputAsync(CancellationToken.None);
            }
            catch { }
            entry.Unfocus();
            page.Close(key);
        }
        list.SelectionChanged += (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is PickItem item) CloseWith(item.Key);
        };

        var body = new VerticalStackLayout { Spacing = 8, Children = { search, count, list } };
        if (allowClear && !string.IsNullOrEmpty(current))
        {
            var clear = new Button { Text = "Limpar resposta", Style = S("SoftButton") };
            clear.Clicked += (_, _) => CloseWith("");
            body.Children.Add(clear);
        }
        page.SetContent(title, subtitle, body, showCancel: true, scroll: false);

        // Rola até a opção atual.
        page.Shown += (_, _) =>
        {
            var idx = all.FindIndex(i => i.Selected);
            if (idx > 3) list.ScrollTo(idx, position: ScrollToPosition.Center, animate: false);
        };
        return await page.ShowAsync(Nav);
    }

    /// <summary>Texto longo, em várias linhas (ex.: colar opções). Devolve null se cancelou.</summary>
    public static async Task<string?> PromptMultilineAsync(string title, string? message, string accept, string? placeholder = null)
    {
        var page = new SheetPage();
        var body = new VerticalStackLayout { Spacing = 14 };
        body.Children.Add(new Label { Text = title, Style = S("SectionTitle"), FontSize = 19 });
        if (!string.IsNullOrWhiteSpace(message))
            body.Children.Add(new Label { Text = message, Style = S("Muted"), FontSize = 14 });
        var editor = new Editor { Placeholder = placeholder, TextColor = R("TextDark"), FontSize = 15, HeightRequest = ScreenHeight() * 0.3 };
        body.Children.Add(new Border
        {
            BackgroundColor = R("Surface"),
            Stroke = R("CardStroke"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(10, 2),
            Content = editor
        });
        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 12
        };
        var cancelButton = new Button { Text = "Cancelar", Style = S("SoftButton") };
        var acceptButton = new Button { Text = accept, Style = S("PrimaryButton") };
        cancelButton.Clicked += (_, _) => page.Close(null);
        acceptButton.Clicked += (_, _) => page.Close("ok");
        buttons.Add(cancelButton, 0, 0);
        buttons.Add(acceptButton, 1, 0);
        body.Children.Add(buttons);
        page.SetContent(null, null, body, showCancel: false);
        page.Shown += (_, _) => editor.Focus();
        return await page.ShowAsync(Nav) == "ok" ? editor.Text ?? "" : null;
    }

    private static View BuildRow(SheetOption opt, Action onTap)
    {
        var textColor = opt.Destructive ? R("Danger") : R("TextDark");
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 14
        };

        if (opt.Icon != null)
        {
            grid.Add(new Border
            {
                Style = S("IconBadge"),
                WidthRequest = 40,
                HeightRequest = 40,
                BackgroundColor = opt.Destructive ? R("DangerSoft") : opt.Selected ? R("White") : R("Green100"),
                Content = new Path
                {
                    Data = opt.Icon,
                    Style = S("Icon"),
                    WidthRequest = 20,
                    HeightRequest = 20,
                    Fill = new SolidColorBrush(opt.Destructive ? R("Danger") : R("Green700"))
                }
            }, 0, 0);
        }

        var texts = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        texts.Children.Add(new Label
        {
            Text = opt.Title,
            FontSize = 15,
            FontFamily = "OpenSansSemibold",
            TextColor = textColor
        });
        if (!string.IsNullOrWhiteSpace(opt.Description))
            texts.Children.Add(new Label { Text = opt.Description, FontSize = 12.5, TextColor = R("TextMuted") });
        grid.Add(texts, opt.Icon != null ? 1 : 0, 0);
        if (opt.Icon == null) Grid.SetColumnSpan(texts, 2);

        if (!string.IsNullOrEmpty(opt.Badge))
        {
            grid.Add(new Border
            {
                Style = S("Chip"),
                VerticalOptions = LayoutOptions.Center,
                Content = new Label { Text = opt.Badge, Style = S("ChipLabel") }
            }, 2, 0);
        }
        else if (opt.Selected)
        {
            grid.Add(new Path { Data = IconSet.Check, Style = S("Icon"), WidthRequest = 20, HeightRequest = 20 }, 2, 0);
        }

        var row = new Border
        {
            BackgroundColor = opt.Selected ? R("Green100") : Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(10, 10),
            Content = grid
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            row.BackgroundColor = R("Green100");
            await Task.Delay(60);
            onTap();
        };
        row.GestureRecognizers.Add(tap);
        return row;
    }

    /// <summary>
    /// Folha presa embaixo, com fundo escurecido. No Android é mostrada numa janela própria (Dialog) transparente,
    /// por cima de tudo, inclusive da barra de título; fecha ao tocar fora ou no voltar.
    /// </summary>
    private class SheetPage
    {
        private readonly TaskCompletionSource<string?> _tcs = new();
        private readonly Grid _root;
        private readonly ContentView _dim;
        private readonly Border _sheet;
        private bool _closing;
#if ANDROID
        private Android.Views.View? _native;
        private BackCallback? _back;

        private class BackCallback : AndroidX.Activity.OnBackPressedCallback
        {
            private readonly Action _onBack;
            public BackCallback(Action onBack) : base(true) => _onBack = onBack;
            public override void HandleOnBackPressed() => _onBack();
        }

        private class InsetsListener : Java.Lang.Object, AndroidX.Core.View.IOnApplyWindowInsetsListener
        {
            private readonly Action<int> _onBottom;
            public InsetsListener(Action<int> onBottom) => _onBottom = onBottom;
            public AndroidX.Core.View.WindowInsetsCompat OnApplyWindowInsets(Android.Views.View? v, AndroidX.Core.View.WindowInsetsCompat? insets)
            {
                if (insets != null)
                {
                    var ime = insets.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.Ime());
                    var nav = insets.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.NavigationBars());
                    _onBottom(Math.Max(ime.Bottom, nav.Bottom));
                }
                return insets!;
            }
        }
#endif

        public event EventHandler? Shown;

        public SheetPage()
        {
            _dim = new ContentView { BackgroundColor = Color.FromRgba(5, 31, 32, 120), Opacity = 0 };
            var dimTap = new TapGestureRecognizer();
            dimTap.Tapped += (_, _) => Close(null);
            _dim.GestureRecognizers.Add(dimTap);

            _sheet = new Border
            {
                BackgroundColor = R("White"),
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(28, 28, 0, 0) },
                Padding = new Thickness(18, 12, 18, 28),
                VerticalOptions = LayoutOptions.End,
                MaximumWidthRequest = 640,
                TranslationY = 2000
            };

            _root = new Grid { BackgroundColor = Colors.Transparent };
            _root.Add(_dim);
            _root.Add(_sheet);
        }

        public void SetContent(string? title, string? subtitle, View body, bool showCancel, bool scroll = true)
        {
            var stack = new VerticalStackLayout { Spacing = 10 };
            stack.Children.Add(new Border
            {
                WidthRequest = 40,
                HeightRequest = 4,
                StrokeThickness = 0,
                BackgroundColor = R("CardStroke"),
                StrokeShape = new RoundRectangle { CornerRadius = 2 },
                HorizontalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });

            if (!string.IsNullOrWhiteSpace(title))
                stack.Children.Add(new Label { Text = title, Style = S("SectionTitle"), Margin = new Thickness(8, 0), MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation });
            if (!string.IsNullOrWhiteSpace(subtitle))
                stack.Children.Add(new Label { Text = subtitle, Style = S("Muted"), Margin = new Thickness(8, 0) });

            // Listas longas rolam; a folha nunca passa de ~70% da altura da tela.
            var info = DeviceDisplay.Current.MainDisplayInfo;
            var screenHeight = info.Height / Math.Max(1, info.Density);
            if (scroll) stack.Children.Add(new ScrollView { Content = body, MaximumHeightRequest = screenHeight * 0.68 });
            else stack.Children.Add(body);

            if (showCancel)
            {
                var cancel = new Button { Text = "Cancelar", Style = S("SoftButton"), Margin = new Thickness(0, 6, 0, 0) };
                cancel.Clicked += (_, _) => Close(null);
                stack.Children.Add(cancel);
            }
            _sheet.Content = stack;
        }

        public async Task<string?> ShowAsync(INavigation? nav)
        {
#if ANDROID
            var activity = Platform.CurrentActivity;
            var mauiContext = Application.Current?.Windows.FirstOrDefault()?.Page?.Handler?.MauiContext;
            if (activity?.Window?.DecorView is not Android.Views.ViewGroup decor || mauiContext is null) return null;

            // A folha entra na própria janela do app, por cima de tudo (inclusive da barra de título).
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(_root, mauiContext);
            native.Clickable = true; // não deixa toques passarem para a página de baixo
            decor.AddView(native, new Android.Views.ViewGroup.LayoutParams(
                Android.Views.ViewGroup.LayoutParams.MatchParent, Android.Views.ViewGroup.LayoutParams.MatchParent));
            _native = native;

            // Barra de navegação do sistema e teclado: a folha sobe para não ficar escondida.
            AndroidX.Core.View.ViewCompat.SetOnApplyWindowInsetsListener(native, new InsetsListener(bottomPx =>
            {
                var density = activity.Resources?.DisplayMetrics?.Density ?? 1f;
                MainThread.BeginInvokeOnMainThread(() => _root.Padding = new Thickness(0, 0, 0, bottomPx / density));
            }));
            AndroidX.Core.View.ViewCompat.RequestApplyInsets(native);

            if (activity is AndroidX.Activity.ComponentActivity ca)
            {
                _back = new BackCallback(() => Close(null));
                ca.OnBackPressedDispatcher.AddCallback(_back);
            }

            _ = AnimateInAsync();
            return await _tcs.Task;
#else
            return null;
#endif
        }

        private async Task AnimateInAsync()
        {
            await Task.Delay(30);
            var h = _sheet.Height > 0 ? _sheet.Height : 600;
            _sheet.TranslationY = h;
            _ = _dim.FadeToAsync(1, 180);
            await _sheet.TranslateToAsync(0, 0, 220, Easing.CubicOut);
            Shown?.Invoke(this, EventArgs.Empty);
        }

        public async void Close(string? result)
        {
            if (_closing) return;
            _closing = true;
            try
            {
                _ = _dim.FadeToAsync(0, 150);
                await _sheet.TranslateToAsync(0, Math.Max(400, _sheet.Height), 170, Easing.CubicIn);
            }
            catch { /* janela já fechada */ }
#if ANDROID
            try
            {
                // Campo de texto da folha com foco: fecha o teclado junto.
                if (_native?.WindowToken is { } token &&
                    Platform.CurrentActivity?.GetSystemService(Android.Content.Context.InputMethodService) is Android.Views.InputMethods.InputMethodManager imm)
                    imm.HideSoftInputFromWindow(token, Android.Views.InputMethods.HideSoftInputFlags.None);
            }
            catch { }
            try
            {
                _back?.Remove();
                if (_native?.Parent is Android.Views.ViewGroup parent) parent.RemoveView(_native);
            }
            catch { /* já removida */ }
            _back = null;
            _native = null;
            _root.Handler?.DisconnectHandler();
#endif
            _tcs.TrySetResult(result);
        }
    }
}