using MilaCollect.Resources.Styles;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

[QueryProperty(nameof(FormId), "formId")]
public partial class ResponsesListPage : ContentPage
{
    private string _formId = "";
    public string FormId
    {
        get => _formId;
        set => _formId = value;
    }

    public ResponsesListPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        var form = await FormRepository.Instance.GetDefinitionAsync(_formId);
        Title = form is null ? "Respostas salvas" : $"Respostas — {form.Title}";

        await LoadResponsesAsync();
    }

    private async void OnExportarClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync($"{nameof(ExportPage)}?formId={_formId}");
    }

    private async Task LoadResponsesAsync()
    {
        var saved = await DatabaseService.Instance.GetAllResponsesAsync();

        var items = saved
            .Where(r => r.FormId == _formId)
            .Select(ResponseListItem.From)
            .OrderByDescending(i => i.IsDraft)
            .ThenByDescending(i => i.SortDate)
            .ToList();

        ResponsesCollectionView.ItemsSource = items;
        EmptyLabel.IsVisible = items.Count == 0;
    }

    private async void OnExcluirClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not int id) return;

        var response = await DatabaseService.Instance.GetResponseAsync(id);
        if (response is null) return;

        var mensagemAviso = response.SyncedAt.HasValue
            ? "Esta resposta já foi sincronizada com a planilha. Excluir aqui remove apenas do celular — a linha na planilha do Google precisa ser removida manualmente, se necessário.\n\nDeseja excluir mesmo assim?"
            : "Deseja excluir esta resposta? Essa ação não pode ser desfeita.";
        if (System.IO.Directory.Exists(System.IO.Path.Combine(MediaService.Root, id.ToString())))
            mensagemAviso += "\n\nAs fotos e os áudios desta resposta também serão apagados.";

        var confirmar = await Sheets.ConfirmAsync("Excluir resposta", mensagemAviso, "Excluir", destructive: true, icon: Icons.Delete);
        if (!confirmar) return;

        await DatabaseService.Instance.DeleteResponseAsync(id);
        await LoadResponsesAsync();
    }
    private async void OnResponseTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not int id) return;
        await Shell.Current.GoToAsync($"{nameof(FormRunnerPage)}?formId={_formId}&responseId={id}");
    }
}