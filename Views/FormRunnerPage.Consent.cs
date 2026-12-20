using System.Globalization;
using System.Text.Json;
using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>Termo de consentimento: cartão curto, leitura em tela cheia, "Li e concordo" e recusa.</summary>
public partial class FormRunnerPage
{
    /// <summary>Termos lidos até o fim nesta sessão (para "Exigir leitura até o fim").</summary>
    private readonly HashSet<string> _consentRead = new();

    /// <summary>Primeiro termo da pesquisa ainda sem aceite (a gravação da entrevista espera por ele).</summary>
    private Question? PendingConsent =>
        _form?.AllQuestions().FirstOrDefault(q => q.Type == QuestionType.Consent && q.IsVisible(_answers)
                                                  && _answers.GetValueOrDefault(q.Id) != "sim");

    private static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private View BuildConsent(Question question, string? existingValue)
    {
        var card = BuildCard();
        var stack = new VerticalStackLayout { Spacing = 12 };

        var text = question.ConsentText ?? "";
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        int minutes = Math.Max(1, (int)Math.Round(words / 200.0));
        stack.Children.Add(new Label
        {
            Text = $"Leitura de cerca de {minutes} min" + (question.RequireFullRead ? "  ·  é preciso ler até o fim" : ""),
            FontSize = 13,
            TextColor = R("TextMuted")
        });

        bool accepted = existingValue == "sim";
        if (accepted) _consentRead.Add(question.Id);

        var check = new CheckBox { Color = R("Green700"), IsChecked = accepted, VerticalOptions = LayoutOptions.Center };
        var checkLabel = new Label
        {
            Text = "Li e concordo com os termos da pesquisa",
            FontSize = 15,
            FontFamily = "OpenSansSemibold",
            TextColor = R("TextDark"),
            VerticalOptions = LayoutOptions.Center
        };
        var lockHint = new Label { FontSize = 12.5, TextColor = R("TextMuted") };
        var status = new Label { FontSize = 13, IsVisible = false };

        bool Unlocked() => !question.RequireFullRead || _consentRead.Contains(question.Id);

        void Refresh()
        {
            bool unlocked = Unlocked();
            check.IsEnabled = unlocked;
            checkLabel.Opacity = unlocked ? 1 : 0.45;
            lockHint.IsVisible = !unlocked;
            lockHint.Text = "Leia o termo completo até o fim para liberar o aceite.";
            var value = _answers.GetValueOrDefault(question.Id);
            var at = DateTime.TryParse(_answers.GetValueOrDefault(question.ConsentAtKey), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null;
            if (value == "sim")
            {
                status.IsVisible = true;
                status.TextColor = R("Green700");
                status.Text = "Aceite registrado" + (at is DateTime a ? $" em {a:dd/MM/yyyy HH:mm}" : "");
            }
            else if (value == "nao")
            {
                status.IsVisible = true;
                status.TextColor = R("Danger");
                status.Text = "Não concordou" + (at is DateTime a ? $" ({a:dd/MM/yyyy HH:mm})" : "");
            }
            else status.IsVisible = false;
        }

        var read = IconPill("Ler o termo completo", Icons.Description, async () =>
        {
            var reached = await ConsentReaderPage.ShowAsync(question.Text, question.ConsentText, question.RequireFullRead,
                _consentRead.Contains(question.Id));
            if (reached) _consentRead.Add(question.Id);
            Refresh();
        });
        stack.Children.Add(read);

        check.CheckedChanged += (_, e) =>
        {
            if (e.Value && !Unlocked()) { check.IsChecked = false; return; }
            if (e.Value)
            {
                _answers[question.ConsentAtKey] = Now();
                SetAnswer(question.Id, "sim");
            }
            else if (_answers.GetValueOrDefault(question.Id) == "sim")
            {
                _answers.Remove(question.ConsentAtKey);
                SetAnswer(question.Id, "");
            }
            Refresh();
            ApplySkipLogic();
            BuildInterviewBar();
        };
        var row = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 4 };
        row.Add(check, 0, 0);
        row.Add(checkLabel, 1, 0);
        var labelTap = new TapGestureRecognizer();
        labelTap.Tapped += (_, _) => { if (check.IsEnabled) check.IsChecked = !check.IsChecked; };
        checkLabel.GestureRecognizers.Add(labelTap);
        stack.Children.Add(new Border
        {
            BackgroundColor = R("Surface"),
            Stroke = R("CardStroke"),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(6, 4, 12, 4),
            Content = row
        });
        stack.Children.Add(lockHint);
        stack.Children.Add(status);

        stack.Children.Add(SmallLink("Não concordo em participar", async () =>
        {
            if (question.ContinueOnRefusal)
            {
                check.IsChecked = false;
                _answers[question.ConsentAtKey] = Now();
                SetAnswer(question.Id, "nao");
                Refresh();
                ApplySkipLogic();
                BuildInterviewBar();
                return;
            }
            var ok = await Sheets.ConfirmAsync("Encerrar a entrevista?",
                "O(A) participante não concordou com o termo. A entrevista será encerrada e registrada como \"Recusou participar\"" +
                " (conta nas recusas da pesquisa, não nas respostas finalizadas).",
                "Encerrar", "Voltar", destructive: true, icon: Icons.Close);
            if (ok) await RefuseAsync(question);
        }, danger: true));

        Refresh();
        card.Content = stack;
        return card;
    }

    /// <summary>Encerra a entrevista e grava a resposta como "Recusou participar".</summary>
    private async Task RefuseAsync(Question consent)
    {
        if (_form is null) return;
        await StopAllMediaAsync(true);
        _answers[consent.Id] = "nao";
        _answers[consent.ConsentAtKey] = Now();

        if (_isPreview)
        {
            _leaving = true;
            CleanupMedia(_answers);
            await Sheets.AlertAsync("Teste: recusa", "Na aplicação real, a entrevista seria encerrada aqui e registrada como \"Recusou participar\".");
            await Shell.Current.GoToAsync("..");
            return;
        }

        _autoSaveCts?.Cancel();
        await _saveLock.WaitAsync();
        try
        {
            var response = (_responseId.HasValue ? await DatabaseService.Instance.GetResponseAsync(_responseId.Value) : null)
                           ?? new SavedResponse { FormId = _form.Id, RespondentName = AuthService.Instance.CurrentUserLabel };
            response.AnswersJson = JsonSerializer.Serialize(_answers);
            response.FormVersion = _form.Version;
            response.IsDraft = false;
            response.Refused = true;
            response.DraftBlockIndex = 0;
            if (_isDraftMode) response.CreatedAt = DateTime.Now;
            response.UpdatedAt = DateTime.Now;
            response.SyncedAt = null;
            _responseId = await DatabaseService.Instance.SaveResponseAsync(response);
            CleanupMedia(_answers);
            _dirty = false;
            _leaving = true;
        }
        finally
        {
            _saveLock.Release();
        }
        await Sheets.AlertAsync("Recusa registrada", "A entrevista foi encerrada e salva como \"Recusou participar\".", icon: Icons.Check);
        await Shell.Current.GoToAsync("..");
    }
}
