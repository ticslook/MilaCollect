using MilaCollect.Models;
using MilaCollect.Resources.Styles;

namespace MilaCollect.Views;

/// <summary>Configurações de foto, localização e áudio no editor de pergunta.</summary>
public partial class QuestionEditorPage
{
    public const string ConsentReminder =
        "Lembre-se de incluir no questionário uma pergunta de consentimento, por exemplo: " +
        "\"O(a) entrevistado(a) autoriza a gravação de voz?\", antes de gravar.";

    private void RenderMediaPanel()
    {
        if (MediaPanel is null) return;
        MediaPanel.Children.Clear();

        switch (_q.Type)
        {
            case QuestionType.Photo:
            {
                int max = _q.EffectiveMaxPhotos;
                MediaPanel.Children.Add(SelectField(max == 1 ? "Quantidade: 1 foto" : $"Quantidade: até {max} fotos", async () =>
                {
                    var key = await Sheets.ChooseAsync("Quantas fotos no máximo?",
                        new[] { 1, 2, 3, 4, 5, 10 }.Select(n => new SheetOption(n.ToString(), n == 1 ? "1 foto" : $"Até {n} fotos", Icons.Camera)
                        { Selected = n == _q.EffectiveMaxPhotos }));
                    if (key is null) return;
                    var v = int.Parse(key);
                    _q.MaxPhotos = v == 1 ? null : v;
                    RenderMediaPanel();
                }));
                MediaPanel.Children.Add(SwitchRow("Permitir escolher da galeria", _q.AllowGallery, on => _q.AllowGallery = on));
                MediaPanel.Children.Add(new Label
                {
                    Text = "As fotos são reduzidas (lado maior de 1600 px) para economizar espaço.",
                    Style = S("Muted"), FontSize = 12
                });
                break;
            }
            case QuestionType.Location:
            {
                MediaPanel.Children.Add(SelectField(_q.DesiredAccuracyMeters is int d ? $"Precisão desejada: até {d} m" : "Precisão desejada: qualquer", async () =>
                {
                    var opts = new List<SheetOption>
                    {
                        new("", "Qualquer", Icons.MyLocation, "Aceita a primeira posição obtida") { Selected = _q.DesiredAccuracyMeters is null }
                    };
                    opts.AddRange(new[] { 5, 10, 20, 50, 100 }.Select(n => new SheetOption(n.ToString(), $"Até {n} m", Icons.MyLocation,
                        n <= 10 ? "Exige céu aberto; pode demorar" : null) { Selected = _q.DesiredAccuracyMeters == n }));
                    var key = await Sheets.ChooseAsync("Precisão desejada", opts,
                        "Se o GPS não alcançar, o entrevistador pode tentar de novo ou usar assim.");
                    if (key is null) return;
                    _q.DesiredAccuracyMeters = key.Length == 0 ? null : int.Parse(key);
                    RenderMediaPanel();
                }));
                break;
            }
            case QuestionType.Audio:
                MediaPanel.Children.Add(AudioDurationField());
                break;
            default:
                if (_q.HasAnswerAudio)
                {
                    MediaPanel.Children.Add(new Label { Text = "Áudio da resposta", Style = S("FieldLabel") });
                    MediaPanel.Children.Add(AudioDurationField());
                }
                break;
        }
        MediaPanel.IsVisible = MediaPanel.Children.Count > 0;
    }

    private View AudioDurationField() =>
        SelectField($"Duração máxima: {_q.EffectiveMaxAudioMinutes} min", async () =>
        {
            var key = await Sheets.ChooseAsync("Duração máxima do áudio",
                new[] { 1, 2, 5, 10, 30, 60 }.Select(n => new SheetOption(n.ToString(), $"{n} min", Icons.Mic)
                { Selected = n == _q.EffectiveMaxAudioMinutes }));
            if (key is null) return;
            var v = int.Parse(key);
            _q.MaxAudioMinutes = v == Question.DefaultMaxAudioMinutes ? null : v;
            RenderMediaPanel();
        });

    private View SwitchRow(string text, bool value, Action<bool> changed)
    {
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) } };
        grid.Add(new Label { Text = text, TextColor = R("TextDark"), FontSize = 15, VerticalOptions = LayoutOptions.Center }, 0, 0);
        var sw = new Switch { IsToggled = value, OnColor = R("Green300"), ThumbColor = R("Green700"), VerticalOptions = LayoutOptions.Center };
        sw.Toggled += (_, e) => changed(e.Value);
        grid.Add(sw, 1, 0);
        return grid;
    }

    private async Task ToggleAnswerAudioAsync()
    {
        _q.RecordAudio = !_q.RecordAudio;
        RenderMediaPanel();
        RenderChips();
        if (_q.RecordAudio)
            await Sheets.AlertAsync("Gravar áudio da resposta",
                "O entrevistador verá o botão \"Gravar áudio\" abaixo desta pergunta.\n\n" + ConsentReminder, icon: Icons.Mic);
    }

    /// <summary>Remove configurações de mídia que não valem para o tipo atual.</summary>
    private void CleanMediaSettings()
    {
        if (_q.Type != QuestionType.Photo) { _q.AllowGallery = false; _q.MaxPhotos = null; }
        if (_q.Type != QuestionType.Location) _q.DesiredAccuracyMeters = null;
        if (!_q.SupportsAnswerAudio) _q.RecordAudio = false;
        if (_q.Type != QuestionType.Audio && !_q.HasAnswerAudio) _q.MaxAudioMinutes = null;
    }
}
