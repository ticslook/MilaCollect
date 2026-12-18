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

    private void SetBusy(string? text)
    {
        if (text is null) { BusyOverlay.IsVisible = false; return; }
        BusyLabel.Text = text;
        BusyOverlay.IsVisible = true;
    }

    private async void OnSincronizarTodasClicked(object? sender, EventArgs e)
    {
        var formId = _formId;
        await SyncUi.RunAsync(SetBusy, r => r.FormId == formId, "nesta pesquisa");
        await LoadResponsesAsync();
    }

    private async void OnSincronizarClicked(object? sender, EventArgs e)
    {
        if (sender is not Button button || button.CommandParameter is not int id) return;
        await SyncUi.RunAsync(SetBusy, r => r.Id == id, "nesta resposta");
        await LoadResponsesAsync();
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
            ? "Esta resposta já foi enviada ao servidor. Excluir aqui remove apenas deste aparelho; no servidor (painel do site) ela continua.\n\nDeseja excluir mesmo assim?"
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