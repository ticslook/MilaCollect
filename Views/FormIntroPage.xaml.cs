using MilaCollect.Resources.Styles;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

[QueryProperty(nameof(FormId), "formId")]
public partial class FormIntroPage : ContentPage
{
    private List<SavedResponse> _drafts = new();
    private FormDefinition? _form;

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
