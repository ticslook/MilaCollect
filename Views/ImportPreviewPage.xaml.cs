using MilaCollect.Resources.Styles;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>Mostra o conteúdo de um arquivo .milacollect antes de gravar no aparelho.</summary>
[QueryProperty(nameof(FilePath), "path")]
public partial class ImportPreviewPage : ContentPage
{
    private FormDefinition? _form;
    private bool _loaded;

    public string FilePath { get; set; } = "";

    public ImportPreviewPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded) return;
        _loaded = true;

        await FormRepository.Instance.EnsureLoadedAsync();

        FormFileParseResult result;
        try
        {
            var json = await File.ReadAllTextAsync(FilePath);
            result = FormFileService.Parse(json);
        }
        catch (Exception)
        {
            result = new FormFileParseResult { Error = "Não foi possível ler o arquivo." };
        }

        if (!result.Success)
        {
            ErrorLabel.Text = result.Error;
            ErrorCard.IsVisible = true;
            CancelButton.Text = "Voltar";
            return;
        }

        _form = result.Form!;
        TitleLabel.Text = _form.Title;
        DescriptionLabel.Text = _form.Description;
        DescriptionLabel.IsVisible = !string.IsNullOrWhiteSpace(_form.Description);
        VersionChip.Text = $"Versão {_form.Version}";
        AuthorLabel.Text = string.IsNullOrWhiteSpace(_form.Author) ? "Não informado" : _form.Author;
        VersionLabel.Text = _form.Version.ToString();
        BlocksLabel.Text = _form.Blocks.Count.ToString();
        QuestionsLabel.Text = _form.AllQuestions().Count(q => !q.IsFollowUp).ToString();
        PreviewCard.IsVisible = true;
        ImportButton.IsVisible = true;

        var existing = FormRepository.Instance.Get(_form.Id);
        if (existing != null)
        {
            ExistingLabel.Text = existing.Version < _form.Version
                ? $"Você já tem este questionário na versão {existing.Version}. Ao importar, escolha entre atualizar para a versão {_form.Version} ou manter as duas."
                : $"Você já tem este questionário (versão {existing.Version}). Ao importar, escolha entre substituir ou manter as duas.";
            ExistingCard.IsVisible = true;
        }
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        if (_form is null) return;

        var existing = FormRepository.Instance.Get(_form.Id);
        LocalForm target;

        if (existing is null)
        {
            target = NewImported(_form.Id);
        }
        else
        {
            const string atualizar = "atualizar";
            const string manter = "manter";
            var choice = await Sheets.ChooseAsync("Este questionário já existe no aparelho", new[]
            {
                new SheetOption(atualizar,
                    existing.Version < _form.Version ? $"Atualizar para versão {_form.Version}" : $"Substituir pela versão {_form.Version}",
                    Icons.Refresh, $"A versão {existing.Version} do aparelho é trocada; as respostas continuam salvas"),
                new SheetOption(manter, "Manter as duas", Icons.Copy, "A importada entra como outra pesquisa"),
            });
            if (choice == atualizar)
            {
                if (existing.IsEditable && !await Sheets.ConfirmAsync("Substituir pesquisa editável?",
                        "A pesquisa atual foi criada ou editada neste aparelho. Ao substituir, ela passa a ser só para aplicar (não editável). As respostas já coletadas continuam salvas.",
                        "Substituir", destructive: true, icon: Icons.Warning))
                    return;

                target = existing;
                target.Origin = FormOrigin.Imported;
                target.IsEditable = false;
                target.IsArchived = false;
            }
            else if (choice == manter)
            {
                _form.Id = Guid.NewGuid().ToString("N");
                _form.Title = $"{_form.Title} (importada)";
                target = NewImported(_form.Id);
            }
            else
            {
                return;
            }
        }

        await FormRepository.Instance.SaveAsync(target, _form);
        await Sheets.AlertAsync("Questionário importado",
            $"\"{_form.Title}\" está na aba Pesquisas, pronto para aplicar.");
        await Shell.Current.GoToAsync("..");
    }

    private LocalForm NewImported(string id) => new()
    {
        Id = id,
        Origin = FormOrigin.Imported,
        IsEditable = false,
        AuthorName = _form?.Author,
        CreatedAt = DateTime.Now
    };

    private async void OnCancelClicked(object? sender, EventArgs e) => await Shell.Current.GoToAsync("..");
}
