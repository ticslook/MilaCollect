using MilaCollect.Models;
using MilaCollect.Resources.Styles;

namespace MilaCollect.Views;

/// <summary>Configuração do termo de consentimento no editor de pergunta.</summary>
public partial class QuestionEditorPage
{
    private Label? _consentInfo;

    private void RenderConsentPanel()
    {
        if (ConsentPanel is null) return;
        ConsentPanel.Children.Clear();
        ConsentPanel.IsVisible = _q.Type == QuestionType.Consent;
        if (!ConsentPanel.IsVisible) return;

        ConsentPanel.Children.Add(new Label { Text = "Texto completo do termo", Style = S("FieldLabel") });
        ConsentPanel.Children.Add(new Label
        {
            Text = "Cole o termo aqui (pode ser longo). Formatação simples: # Título, ## Subtítulo, **negrito**, *itálico*, " +
                   "\"- \" para listas e uma linha em branco entre parágrafos.",
            Style = S("Muted"),
            FontSize = 12
        });
        var editor = new Editor
        {
            Text = _q.ConsentText ?? "",
            Placeholder = "# Termo de Consentimento Livre e Esclarecido\n\nVocê está sendo convidado(a) a participar…",
            HeightRequest = 260,
            TextColor = R("TextDark"),
            FontSize = 14
        };
        editor.TextChanged += (_, e) =>
        {
            _q.ConsentText = e.NewTextValue;
            UpdateConsentInfo();
        };
        ConsentPanel.Children.Add(new Border
        {
            BackgroundColor = R("Surface"),
            Stroke = R("CardStroke"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(10, 2),
            Content = editor
        });
        _consentInfo = new Label { Style = S("Muted"), FontSize = 12 };
        ConsentPanel.Children.Add(_consentInfo);
        UpdateConsentInfo();

        var preview = new Button { Text = "Ver como fica", Style = S("SoftButton"), HorizontalOptions = LayoutOptions.Start, Padding = new Thickness(20, 0) };
        preview.Clicked += async (_, _) => await ConsentReaderPage.ShowAsync(
            string.IsNullOrWhiteSpace(TextEditor.Text) ? "Termo de consentimento" : TextEditor.Text.Trim(), _q.ConsentText, _q.RequireFullRead);
        ConsentPanel.Children.Add(preview);

        ConsentPanel.Children.Add(SwitchRow("Exigir leitura até o fim", _q.RequireFullRead, on => _q.RequireFullRead = on));
        ConsentPanel.Children.Add(new Label
        {
            Text = "O \"Li e concordo\" só é liberado depois de rolar o termo até o fim.",
            Style = S("Muted"),
            FontSize = 12,
            Margin = new Thickness(0, -6, 0, 0)
        });

        ConsentPanel.Children.Add(SelectField(_q.ContinueOnRefusal ? "Se não concordar: continuar a entrevista" : "Se não concordar: encerrar a entrevista", async () =>
        {
            var key = await Sheets.ChooseAsync("Se o(a) participante não concordar", new[]
            {
                new SheetOption("", "Encerrar a entrevista", Icons.Close,
                    "Salva a resposta como \"Recusou participar\" (conta nas recusas)") { Selected = !_q.ContinueOnRefusal },
                new SheetOption(Question.RefusalContinue, "Continuar a entrevista", Icons.ChevronRight,
                    "Registra \"Não concordou\" e segue para as próximas perguntas") { Selected = _q.ContinueOnRefusal },
            });
            if (key is null) return;
            _q.ConsentRefusal = key.Length == 0 ? null : key;
            RenderConsentPanel();
        }));
        ConsentPanel.Children.Add(new Label
        {
            Text = "Se a pesquisa grava a entrevista inteira, o botão Gravar só funciona depois do aceite.",
            Style = S("Muted"),
            FontSize = 12
        });
    }

    private void UpdateConsentInfo()
    {
        if (_consentInfo is null) return;
        var text = _q.ConsentText ?? "";
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        _consentInfo.Text = words == 0
            ? "Nenhum texto ainda."
            : $"{words} palavras  ·  cerca de {Math.Max(1, (int)Math.Round(words / 200.0))} min de leitura";
    }

    /// <summary>Limpa as configurações do termo quando o tipo não é termo; confere o texto quando é.</summary>
    private IEnumerable<string> CleanConsentSettings()
    {
        if (_q.Type != QuestionType.Consent)
        {
            _q.ConsentText = null;
            _q.RequireFullRead = false;
            _q.ConsentRefusal = null;
            yield break;
        }
        _q.ConsentText = _q.ConsentText?.Trim();
        if (string.IsNullOrWhiteSpace(_q.ConsentText)) yield return "Cole o texto completo do termo.";
    }
}
