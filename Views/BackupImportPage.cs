using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace MilaCollect.Views;

/// <summary>
/// Prévia de um arquivo de transferência (.milabackup) antes de gravar: pesquisa, quantas respostas, fotos e
/// áudios, e quantas são novas, atualizadas ou iguais às deste aparelho. Query "path" = arquivo no cache.
/// </summary>
[QueryProperty(nameof(FilePath), "path")]
public class BackupImportPage : ContentPage
{
    private readonly VerticalStackLayout _content = new() { Padding = new Thickness(20, 24), Spacing = 16 };
    private readonly Button _importButton;
    private readonly Button _cancelButton;
    private BackupPreview? _preview;
    private bool _loaded;
    private bool _busy;

    public string FilePath { get; set; } = "";

    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    public BackupImportPage()
    {
        Title = "Importar respostas";
        BackgroundColor = R("Surface");

        _importButton = new Button { Text = "Importar respostas", Style = S("PrimaryButton"), IsVisible = false };
        _importButton.Clicked += OnImportClicked;
        _cancelButton = new Button { Text = "Cancelar", Style = S("SoftButton") };
        _cancelButton.Clicked += async (_, _) => await Shell.Current.GoToAsync("..");

        _content.Children.Add(new ActivityIndicator { IsRunning = true, Color = R("Green700"), Margin = new Thickness(0, 40) });
        var footer = new VerticalStackLayout { Padding = new Thickness(20, 8, 20, 20), Spacing = 10, Children = { _importButton, _cancelButton } };

        var grid = new Grid { RowDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        grid.Add(new ScrollView { Content = _content }, 0, 0);
        grid.Add(footer, 0, 1);
        Content = grid;
        _content.SizeChanged += (_, _) => Layouts.CenterContent(_content, 20);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;

        _preview = await BackupService.ReadAsync(FilePath);
        _content.Children.Clear();
        if (!_preview.Success)
        {
            _content.Children.Add(Card(Icons.Warning, "Não foi possível importar", _preview.Error ?? "Arquivo inválido.", danger: true));
            _cancelButton.Text = "Voltar";
            return;
        }
        Render(_preview);
    }

    private void Render(BackupPreview p)
    {
        var m = p.Manifest!;
        var form = p.Form!;

        // Cartão principal: pesquisa e origem.
        var head = new VerticalStackLayout { Spacing = 10 };
        var top = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) } };
        top.Add(new Border { Style = S("IconBadge"), Content = new Path { Data = Icons.SwapDevice, Style = S("Icon") } }, 0, 0);
        top.Add(new Border
        {
            Style = S("Chip"),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
            Content = new Label { Text = $"Versão {form.Version}", Style = S("ChipLabel") }
        }, 1, 0);
        head.Children.Add(top);
        head.Children.Add(new Label { Text = form.Title, Style = S("PageTitle") });
        head.Children.Add(new Label
        {
            Text = $"De: {m.AparelhoNome ?? "outro aparelho"}  ·  gerado em {m.CriadoEm:dd/MM/yyyy HH:mm}",
            Style = S("Muted"),
            FontSize = 14
        });
        head.Children.Add(new BoxView { HeightRequest = 1, Color = R("CardStroke") });

        var parts = new List<string> { $"{p.Finished} finalizada(s)" };
        if (p.Refusals > 0) parts.Add($"{p.Refusals} recusa(s)");
        if (p.Drafts > 0) parts.Add($"{p.Drafts} em andamento");
        var media = new List<string>();
        if (p.Photos > 0) media.Add(p.Photos == 1 ? "1 foto" : $"{p.Photos} fotos");
        if (p.Audios > 0) media.Add(p.Audios == 1 ? "1 áudio" : $"{p.Audios} áudios");
        head.Children.Add(new Label
        {
            Text = $"{p.Responses.Count} resposta(s) ({string.Join(", ", parts)})" + (media.Count > 0 ? $", {string.Join(", ", media)}" : ""),
            Style = S("CardTitle")
        });

        var compare = new List<string>
        {
            $"{p.Count(BackupItemStatus.New)} nova(s)",
            $"{p.Count(BackupItemStatus.Updated)} atualizada(s)",
            $"{p.Count(BackupItemStatus.Same)} igual(is)"
        };
        head.Children.Add(new Label { Text = string.Join(", ", compare), FontSize = 15, TextColor = R("TextDark") });
        if (p.Count(BackupItemStatus.LocalIsNewer) is int newer and > 0)
            head.Children.Add(new Label
            {
                Text = $"{newer} já foi(ram) alterada(s) depois neste aparelho: fica(m) a versão daqui.",
                Style = S("Muted"),
                FontSize = 13
            });
        _content.Children.Add(new Border { Style = S("Card"), Padding = 22, Content = head });

        // Situação da pesquisa neste aparelho.
        if (p.ExistingForm is null)
            _content.Children.Add(Card(Icons.Download, "Pesquisa nova neste aparelho",
                "O questionário vem junto e será adicionado à aba Pesquisas (só para aplicar; use \"Duplicar para editar\" se precisar mudar)."));
        else if (p.ExistingForm.Version != form.Version)
            _content.Children.Add(Card(Icons.Info, "Versões diferentes",
                $"Este aparelho tem a pesquisa na versão {p.ExistingForm.Version}; o arquivo traz a versão {form.Version}. " +
                "A pesquisa daqui não muda, e cada resposta mantém a versão em que foi coletada."));

        _content.Children.Add(new Label
        {
            Text = "Respostas iguais não são duplicadas. Se a mesma resposta foi alterada nos dois aparelhos, fica a alterada por último.",
            Style = S("Muted"),
            FontSize = 13,
            Margin = new Thickness(4, 0)
        });

        bool nothing = p.Count(BackupItemStatus.New) + p.Count(BackupItemStatus.Updated) == 0;
        _importButton.IsVisible = true;
        _importButton.Text = nothing && p.ExistingForm != null ? "Nada novo para importar" : "Importar respostas";
        _importButton.IsEnabled = !(nothing && p.ExistingForm != null);
    }

    private View Card(Geometry icon, string title, string text, bool danger = false)
    {
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 14 };
        grid.Add(new Border
        {
            Style = S("IconBadge"),
            BackgroundColor = danger ? R("DangerSoft") : R("Green100"),
            Content = new Path { Data = icon, Style = S("Icon"), Fill = new SolidColorBrush(danger ? R("Danger") : R("Green700")) }
        }, 0, 0);
        grid.Add(new VerticalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Label { Text = title, Style = S("CardTitle") },
                new Label { Text = text, Style = S("Muted"), FontSize = 14 }
            }
        }, 1, 0);
        return new Border { Style = S("Card"), Padding = 18, Content = grid };
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        if (_preview is null || _busy) return;
        _busy = true;
        _importButton.IsEnabled = false;
        _importButton.Text = "Importando…";
        try
        {
            var r = await BackupService.ImportAsync(_preview);
            var lines = new List<string>();
            if (r.FormCreated) lines.Add($"Pesquisa \"{_preview.Form!.Title}\" adicionada.");
            lines.Add($"{r.Added} resposta(s) nova(s), {r.Updated} atualizada(s), {r.Same} igual(is).");
            if (r.KeptLocal > 0) lines.Add($"{r.KeptLocal} mantida(s) como estavam neste aparelho (alteradas depois).");
            await Sheets.AlertAsync("Respostas importadas", string.Join("\n", lines), icon: Icons.Check);
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível importar", ex.Message);
            _importButton.IsEnabled = true;
            _importButton.Text = "Importar respostas";
        }
        finally
        {
            _busy = false;
        }
    }
}
