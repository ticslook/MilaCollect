using CommunityToolkit.Maui.Storage;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

[QueryProperty(nameof(FormId), "formId")]
public partial class ExportPage : ContentPage
{
    private readonly ExportOptions _options = new();
    private FormDefinition? _form;
    private List<SavedResponse> _responses = new();

    public string FormId { get; set; } = "";

    public ExportPage()
    {
        InitializeComponent();
        Body.SizeChanged += (_, _) => Layouts.CenterContent(Body, 20);
        Paint();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _form = await FormRepository.Instance.GetDefinitionAsync(FormId);
        _responses = await DatabaseService.Instance.GetResponsesForFormAsync(FormId);
        if (_form is null) return;

        TitleLabel.Text = _form.Title;
        var finished = _responses.Count(r => !r.IsDraft);
        var drafts = _responses.Count - finished;
        var refused = _responses.Count(r => !r.IsDraft && r.Refused);
        CountLabel.Text = $"{finished - refused} finalizada(s)" + (refused > 0 ? $"  ·  {refused} recusa(s)" : "")
                          + (drafts > 0 ? $"  ·  {drafts} em andamento" : "");
        DraftsHint.Text = drafts > 0
            ? $"Adiciona {drafts} questionário(s) ainda não finalizado(s), com status \"rascunho\"."
            : "Não há questionários em andamento.";
        DraftsSwitch.IsEnabled = drafts > 0;

        MediaCard.IsVisible = _form.HasMediaFiles;
        MediaHint.Text = "Gera um .zip com a planilha e as pastas fotos/ e audios/. Na planilha, cada célula traz o caminho do arquivo.";
    }

    private static Color R(string key) => (Color)Application.Current!.Resources[key];

    private static void PaintToggle(Button button, bool on)
    {
        button.BackgroundColor = on ? R("Green700") : R("White");
        button.TextColor = on ? R("White") : R("TextDark");
        button.BorderColor = on ? R("Green700") : R("CardStroke");
        button.BorderWidth = 1;
        button.CornerRadius = 24;
        button.HeightRequest = 48;
        button.FontFamily = "OpenSansSemibold";
    }

    private void Paint()
    {
        PaintToggle(XlsxButton, _options.Format == ExportFormat.Xlsx);
        PaintToggle(CsvButton, _options.Format == ExportFormat.Csv);
        PaintToggle(LabelsButton, _options.UseLabels);
        PaintToggle(CodesButton, !_options.UseLabels);

        FormatHint.Text = _options.Format == ExportFormat.Xlsx
            ? "Um arquivo com as abas Respostas, Dicionário e Sobre. Abre no Excel, Google Planilhas e LibreOffice."
            : "Dois arquivos: as respostas e o dicionário de variáveis (UTF-8, separados por ponto e vírgula).";
        ValuesHint.Text = _options.UseLabels
            ? "Ex.: \"Ensino médio completo\". Mais fácil de ler."
            : "Ex.: \"medio_completo\". Melhor para análise estatística (SPSS, R).";
    }

    private void OnXlsxClicked(object? sender, EventArgs e) { _options.Format = ExportFormat.Xlsx; Paint(); }
    private void OnCsvClicked(object? sender, EventArgs e) { _options.Format = ExportFormat.Csv; Paint(); }
    private void OnLabelsClicked(object? sender, EventArgs e) { _options.UseLabels = true; Paint(); }
    private void OnCodesClicked(object? sender, EventArgs e) { _options.UseLabels = false; Paint(); }
    private void OnDraftsToggled(object? sender, ToggledEventArgs e) => _options.IncludeDrafts = e.Value;

    private void OnMediaToggled(object? sender, ToggledEventArgs e) => _options.IncludeMedia = e.Value;

    private async Task<List<ExportedFile>?> GenerateAsync()
    {
        if (_form is null) return null;

        var count = _responses.Count(r => _options.IncludeDrafts || !r.IsDraft);
        if (count == 0)
        {
            await Sheets.AlertAsync("Nada para exportar",
                "Esta pesquisa ainda não tem respostas finalizadas neste aparelho.");
            return null;
        }

        SetBusy(true);
        try
        {
            return await ExportService.ExportAsync(_form, _responses, _options);
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível exportar", ex.Message);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Busy.IsRunning = Busy.IsVisible = busy;
        SaveButton.IsEnabled = ShareButton.IsEnabled = !busy;
    }

    private async void OnShareClicked(object? sender, EventArgs e)
    {
        var files = await GenerateAsync();
        if (files is null) return;

        try
        {
            if (files.Count == 1)
                await Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = "Exportar respostas",
                    File = new ShareFile(files[0].Path, files[0].ContentType)
                });
            else
                await Share.Default.RequestAsync(new ShareMultipleFilesRequest
                {
                    Title = "Exportar respostas",
                    Files = files.Select(f => new ShareFile(f.Path, f.ContentType)).ToList()
                });
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível compartilhar", ex.Message);
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        var files = await GenerateAsync();
        if (files is null) return;

        var saved = new List<string>();
        foreach (var file in files)
        {
            await using var stream = File.OpenRead(file.Path);
            var result = await FileSaver.Default.SaveAsync(file.FileName, stream, CancellationToken.None);
            if (result.IsSuccessful)
                saved.Add(result.FilePath ?? file.FileName);
            else if (result.Exception is not null && result.Exception is not OperationCanceledException)
            {
                await Sheets.AlertAsync("Não foi possível salvar", result.Exception.Message);
                return;
            }
            else
            {
                return; // cancelado pelo usuário
            }
        }

        await Sheets.AlertAsync("Arquivo salvo",
            saved.Count == 1 ? $"Salvo em:\n{saved[0]}" : "Arquivos salvos:\n" + string.Join("\n", saved));
    }
}
