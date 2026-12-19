using MilaCollect.Resources.Styles;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

[QueryProperty(nameof(FormId), "formId")]
public partial class FormIntroPage : ContentPage
{
    private List<SavedResponse> _drafts = new();
    private FormDefinition? _form;
    private Task _updateCheck = Task.CompletedTask;

    public string FormId { get; set; } = "";

    public FormIntroPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        await FormRepository.Instance.EnsureLoadedAsync();
        _form = FormRepository.Instance.GetDefinition(FormId);
        var local = FormRepository.Instance.Get(FormId);
        if (_form is null || local is null) return;

        TitleLabel.Text = _form.Title;
        DescriptionLabel.Text = _form.Description;
        DescriptionLabel.IsVisible = !string.IsNullOrWhiteSpace(_form.Description);
        OriginLabel.Text = local.OriginLabel;
        var questions = _form.AllQuestions().Count(q => !q.IsFollowUp);
        MetaLabel.Text = $"Versão {_form.Version}  ·  {_form.Blocks.Count} bloco(s)  ·  {questions} pergunta(s)" +
                         (string.IsNullOrWhiteSpace(_form.Author) ? "" : $"\nAutor: {_form.Author}");

        // Versão nova no servidor? (rápido; sem internet ou com o servidor lento, nada aparece)
        ShowUpdate();
        _updateCheck = CheckUpdateAsync();

        // Questionários desta pesquisa ainda em preenchimento.
        var all = await DatabaseService.Instance.GetResponsesForFormAsync(FormId);
        _drafts = all.Where(r => r.IsDraft)
                     .OrderByDescending(r => r.UpdatedAt ?? r.CreatedAt)
                     .ToList();

        RetomarButton.IsVisible = _drafts.Count > 0;
        RetomarButton.Text = _drafts.Count == 1
            ? "Continuar questionário em andamento"
            : $"Continuar em andamento ({_drafts.Count})";

        // Com rascunho, "Iniciar" vira a ação secundária.
        ContinuarButton.Text = _drafts.Count > 0 ? "Iniciar novo questionário" : "Iniciar pesquisa";
        ContinuarButton.Style = (Style)Application.Current!.Resources[_drafts.Count > 0 ? "SoftButton" : "PrimaryButton"];
    }

    private async Task CheckUpdateAsync()
    {
        await FormUpdates.CheckAsync(FormId);
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        var v = FormUpdates.AvailableVersion(FormId);
        UpdateCard.IsVisible = v is not null;
        if (v is null) return;
        UpdateTitle.Text = "Esta pesquisa foi atualizada";
        UpdateText.Text = $"Há a versão {v} no servidor (este aparelho tem a {_form?.Version}). " +
                          "Baixe a nova versão antes de aplicar, para não usar o questionário antigo.";
    }

    /// <summary>Baixa e atualiza no lugar. Com questionário em andamento, avisa que ele passa para a versão nova.</summary>
    private async Task<bool> BaixarVersaoAsync()
    {
        var v = FormUpdates.AvailableVersion(FormId);
        if (_drafts.Count > 0 && !await Sheets.ConfirmAsync("Questionários em andamento",
                $"{(_drafts.Count == 1 ? "O questionário em andamento continua" : $"Os {_drafts.Count} questionários em andamento continuam")} " +
                $"na versão {v} depois de atualizar. As respostas já dadas ficam; confira as perguntas novas ao continuar.",
                "Baixar nova versão", icon: Icons.CloudDownload))
            return false;

        UpdateButton.IsEnabled = false;
        UpdateButton.Text = "Baixando…";
        try
        {
            await FormUpdates.DownloadAsync(FormId);
            OnAppearing(); // recarrega título, versão e contagens
            await Sheets.AlertAsync("Pesquisa atualizada", $"Este aparelho agora tem a versão {v}.", icon: Icons.CloudDownload);
            return true;
        }
        catch (ServerFormsException ex)
        {
            await Sheets.AlertAsync("Não foi possível baixar", ex.Message);
            return false;
        }
        catch (Exception)
        {
            await Sheets.AlertAsync("Não foi possível baixar", "Confira a internet e tente de novo.");
            return false;
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            UpdateButton.Text = "Baixar nova versão";
        }
    }

    private async void OnBaixarVersaoClicked(object? sender, EventArgs e) => await BaixarVersaoAsync();

    /// <summary>Antes de aplicar: se há versão nova, oferece baixar. Devolve false se a pessoa cancelou.</summary>
    private async Task<bool> ConfirmarVersaoAsync()
    {
        await _updateCheck; // no máximo ~3 s (consulta curta)
        var v = FormUpdates.AvailableVersion(FormId);
        if (v is null) return true;
        var choice = await Sheets.ChooseAsync("Esta pesquisa foi atualizada", new[]
        {
            new SheetOption("baixar", "Baixar nova versão", Icons.CloudDownload, $"Recomendado: aplica a versão {v}."),
            new SheetOption("atual", "Aplicar versão atual", Icons.Assignment, $"Continua com a versão {_form?.Version} deste aparelho.")
        }, $"Há a versão {v} no servidor. Baixe a nova versão antes de aplicar.");
        if (choice is null) return false;
        if (choice == "baixar") return await BaixarVersaoAsync();
        return true;
    }

    private async void OnRetomarClicked(object? sender, EventArgs e)
    {
        if (_drafts.Count == 1)
            await Shell.Current.GoToAsync($"{nameof(FormRunnerPage)}?formId={FormId}&responseId={_drafts[0].Id}");
        else
            await Shell.Current.GoToAsync($"{nameof(ResponsesListPage)}?formId={FormId}");
    }

    private async void OnContinuarClicked(object? sender, EventArgs e)
    {
        if (_form is null) return;
        if (!await ConfirmarVersaoAsync()) return;
        _form = FormRepository.Instance.GetDefinition(FormId) ?? _form; // pode ter sido atualizada agora

        var problems = FormValidator.Validate(_form);
        if (problems.Count > 0)
        {
            var editable = FormRepository.Instance.Get(FormId)?.IsEditable == true;
            var message = "Corrija antes de aplicar:\n\n• " + string.Join("\n• ", problems.Take(8)) +
                          (problems.Count > 8 ? $"\n• ... e mais {problems.Count - 8}" : "");
            if (editable)
            {
                if (await Sheets.ConfirmAsync("Pesquisa incompleta", message, "Editar", "Fechar", icon: Icons.Warning))
                    await Shell.Current.GoToAsync($"{nameof(FormEditorPage)}?formId={FormId}");
            }
            else
            {
                await Sheets.AlertAsync("Pesquisa incompleta", message);
            }
            return;
        }

        await Shell.Current.GoToAsync($"{nameof(FormRunnerPage)}?formId={FormId}");
    }

    private async void OnVerRespostasClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync($"{nameof(ResponsesListPage)}?formId={FormId}");
    }
}
