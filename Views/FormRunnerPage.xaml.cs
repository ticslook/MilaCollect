using MilaCollect.Resources.Styles;
using System.Text.Json;
using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>
/// Aplica um questionário bloco a bloco.
///
/// Modos:
/// - Nova resposta ou rascunho retomado: as respostas são salvas automaticamente como rascunho
///   (SavedResponse.IsDraft = true) a cada alteração. Ao sair, pergunta se quer continuar depois ou descartar.
/// - Edição de uma resposta finalizada: nada é salvo até "Salvar alterações"; ao sair com alterações, avisa que serão perdidas.
/// </summary>
[QueryProperty(nameof(FormId), "formId")]
[QueryProperty(nameof(ResponseId), "responseId")]
public partial class FormRunnerPage : ContentPage
{
    // Modo pré-visualização (editor): formId = FormRepository.PreviewId, nada é gravado.
    private bool _isPreview;

    private const int AutoSaveDelayMs = 600;

    private FormDefinition? _form;
    private int _blockIndex = 0;
    private bool _initialized = false;

    // Registro no banco: rascunho (novo/retomado) ou resposta finalizada em edição.
    private int? _responseId;
    private bool _isDraftMode = true;
    private DateTime _createdAt = DateTime.Now;

    private bool _dirty;      // há alterações ainda não salvas
    private bool _leaving;    // saída já confirmada (não perguntar de novo)
    private CancellationTokenSource? _autoSaveCts;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    private readonly Dictionary<string, string> _answers = new();
    private readonly List<QuestionRuntime> _currentControls = new();
    private Dictionary<string, int>? _numbers;

    public string FormId { get; set; } = "";
    public string ResponseId { get; set; } = "";

    public FormRunnerPage()
    {
        InitializeComponent();

        // Seta "voltar" da barra de título passa pela confirmação de saída.
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior
        {
            Command = new Command(async () => await ConfirmExitAsync())
        });
    }

    private class QuestionRuntime
    {
        public required Question Question { get; init; }
        public View? RootView { get; set; }
        public Label? ErrorLabel { get; set; }
        public bool WasHidden { get; set; }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (Window != null) Window.Stopped += OnWindowStopped;

        if (_initialized) return;
        _initialized = true;

        if (FormId == FormRepository.PreviewId)
        {
            _isPreview = true;
            _form = FormRepository.Instance.PreviewDefinition;
            Title = "Pré-visualização";
        }
        else
        {
            _form = await FormRepository.Instance.GetDefinitionAsync(FormId);
        }

        if (_form is null || _form.Blocks.Count == 0)
        {
            await Sheets.AlertAsync("Pesquisa indisponível", "Não foi possível abrir esta pesquisa.");
            _leaving = true;
            await Shell.Current.GoToAsync("..");
            return;
        }

        if (_isPreview)
            PreviewBanner.IsVisible = true;

        int startBlock = 0;

        if (int.TryParse(ResponseId, out var id) && id > 0)
        {
            var saved = await DatabaseService.Instance.GetResponseAsync(id);
            if (saved != null)
            {
                _responseId = saved.Id;
                _isDraftMode = saved.IsDraft;
                _createdAt = saved.CreatedAt;

                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(saved.AnswersJson);
                if (loaded != null)
                    foreach (var kv in loaded) _answers[kv.Key] = kv.Value;

                if (saved.IsDraft)
                {
                    startBlock = Math.Clamp(saved.DraftBlockIndex, 0, _form.Blocks.Count - 1);
                    Title = "Continuar questionário";
                }
                else
                {
                    Title = "Editar resposta";
                }
            }
        }

        RenderBlock(startBlock);
        _dirty = false;

        BuildInterviewBar();
        if (_form.RecordLocation && !_answers.ContainsKey(FormDefinition.InterviewLocationKey) && (_isDraftMode || _isPreview))
            _ = CaptureInterviewLocationAsync(quiet: true);

        // Retrato do que estava salvo (depois da lógica de pulo), para saber se houve alteração real.
        _originalAnswers = Normalized(_answers);
        UpdateNavState();
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        if (Window != null) Window.Stopped -= OnWindowStopped;

        // Garante que nada digitado se perca (ex.: o sistema fechou a tela).
        if (!_leaving) await SaveDraftAsync();
    }

    // App foi para segundo plano (botão Home, ligação, troca de app): salva na hora.
    private async void OnWindowStopped(object? sender, EventArgs e) => await SaveDraftAsync();

    // Botão "voltar" do Android.
    protected override bool OnBackButtonPressed()
    {
        _ = ConfirmExitAsync();
        return true;
    }

    // ===================== Renderização =====================

    private void RenderBlock(int index)
    {
        if (_form is null) return;
        _blockIndex = index;
        var block = _form.Blocks[_blockIndex];

        BlockTitleLabel.Text = string.IsNullOrWhiteSpace(block.Title) ? $"Bloco {_blockIndex + 1}" : block.Title;
        ProgressLabel.Text = $"{_blockIndex + 1} de {_form.Blocks.Count}";
        BlockProgressBar.Progress = (_blockIndex + 1) / (double)_form.Blocks.Count;

        QuestionsContainer.Children.Clear();
        _currentControls.Clear();
        _numbers = _form.QuestionNumbers();

        foreach (var question in block.Questions)
        {
            var runtime = new QuestionRuntime { Question = question };
            var view = BuildQuestionView(question, runtime);
            runtime.RootView = view;
            _currentControls.Add(runtime);
            QuestionsContainer.Children.Add(view);
        }

        ApplySkipLogic();

        // Novo bloco começa do topo.
        _ = QuestionsScroll.ScrollToAsync(0, 0, false);

        VoltarButton.IsVisible = _blockIndex > 0;

        bool isLastBlock = _blockIndex == _form.Blocks.Count - 1;
        ProximoButton.Text = isLastBlock
            ? (_isPreview ? "Concluir teste" : _isDraftMode ? "Finalizar" : "Salvar alterações")
            : "Próximo";

        UpdateNavState();
    }

    // ===================== Estado do botão Próximo/Finalizar =====================

    private Dictionary<string, string>? _originalAnswers;

    /// <summary>Respostas sem os valores vazios (para comparar com o que estava salvo).</summary>
    private static Dictionary<string, string> Normalized(Dictionary<string, string> answers) =>
        answers.Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
               .ToDictionary(kv => kv.Key, kv => kv.Value.Trim());

    /// <summary>Edição de resposta finalizada: há diferença real em relação ao que estava salvo?</summary>
    private bool HasRealChanges()
    {
        if (_originalAnswers is null) return false;
        var now = Normalized(_answers);
        return now.Count != _originalAnswers.Count
            || now.Any(kv => !_originalAnswers.TryGetValue(kv.Key, out var v) || v != kv.Value);
    }

    /// <summary>Perguntas obrigatórias visíveis do bloco atual ainda sem resposta.</summary>
    private List<Question> MissingRequired() => _currentControls
        .Where(r => r.Question.Required && r.RootView is not { IsVisible: false })
        .Where(r => !r.Question.IsAnswered(_answers.GetValueOrDefault(r.Question.Id)))
        .Select(r => r.Question)
        .ToList();

    /// <summary>Perguntas visíveis do bloco com resposta fora das regras (e o motivo). Atualiza os avisos abaixo de cada uma.</summary>
    private List<(Question Question, string Reason)> InvalidAnswers()
    {
        var list = new List<(Question, string)>();
        foreach (var r in _currentControls)
        {
            string? reason = null;
            if (r.RootView is not { IsVisible: false })
                reason = r.Question.ValidateAnswer(_answers.GetValueOrDefault(r.Question.Id));
            if (r.ErrorLabel != null)
            {
                r.ErrorLabel.Text = reason ?? "";
                r.ErrorLabel.IsVisible = reason != null;
            }
            if (reason != null) list.Add((r.Question, reason));
        }
        return list;
    }

    /// <summary>Ativa "Próximo/Finalizar" só com as obrigatórias respondidas (e, na edição, "Salvar" só com alteração).</summary>
    private void UpdateNavState()
    {
        if (_form is null || ProximoButton is null) return;

        var missing = MissingRequired().Count;
        var invalid = InvalidAnswers();
        bool isLastBlock = _blockIndex == _form.Blocks.Count - 1;
        bool editingNoChanges = !_isDraftMode && !_isPreview && isLastBlock && !HasRealChanges();

        ProximoButton.IsEnabled = missing == 0 && invalid.Count == 0 && !editingNoChanges;

        string hint = missing switch
        {
            0 when invalid.Count == 1 => "Corrija a resposta marcada em vermelho",
            0 when invalid.Count > 1 => $"Corrija as {invalid.Count} respostas marcadas em vermelho",
            0 when editingNoChanges => "Nenhuma alteração para salvar",
            0 => "",
            1 => "Falta 1 resposta obrigatória",
            _ => $"Faltam {missing} respostas obrigatórias"
        };
        NavHintLabel.Text = hint;
        NavHintLabel.IsVisible = hint.Length > 0;
    }

    private Color R(string key) => (Color)Application.Current!.Resources[key];

    private View BuildQuestionView(Question question, QuestionRuntime? runtime = null)
    {
        var container = new VerticalStackLayout { Spacing = 10 };

        container.Children.Add(new Label
        {
            Text = (_form?.NumberedText(question, _numbers) ?? question.Text) + (question.Required ? " *" : ""),
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            TextColor = R("TextDark")
        });

        if (!string.IsNullOrWhiteSpace(question.Note))
        {
            container.Children.Add(new Label
            {
                Text = question.Note,
                FontSize = 13,
                TextColor = R("TextMuted"),
                Padding = new Thickness(12),
                BackgroundColor = R("Green100")
            });
        }

        _answers.TryGetValue(question.Id, out var existingValue);

        switch (question.Type)
        {
            case QuestionType.SingleChoice:
                container.Children.Add(BuildSingleChoice(question, existingValue));
                break;
            case QuestionType.MultiChoice:
                container.Children.Add(BuildMultiChoice(question, existingValue));
                break;
            case QuestionType.Text:
            case QuestionType.Number:
                container.Children.Add(BuildEntry(question, existingValue));
                break;
            case QuestionType.Paragraph:
                container.Children.Add(BuildParagraph(question, existingValue));
                break;
            case QuestionType.Dropdown:
                container.Children.Add(BuildDropdown(question, existingValue));
                break;
            case QuestionType.Time:
                container.Children.Add(BuildTime(question, existingValue));
                break;
            case QuestionType.Rating:
                container.Children.Add(BuildRating(question, existingValue));
                break;
            case QuestionType.ChoiceGrid:
            case QuestionType.CheckboxGrid:
                container.Children.Add(BuildGrid(question, existingValue));
                break;
            case QuestionType.Likert:
                container.Children.Add(BuildLikert(question, existingValue));
                break;
            case QuestionType.YesNo:
                container.Children.Add(BuildSegmented(question, question.ValueOptions(), existingValue));
                break;
            case QuestionType.Date:
                container.Children.Add(BuildDate(question, existingValue));
                break;
            case QuestionType.Photo:
                container.Children.Add(BuildPhoto(question, existingValue));
                break;
            case QuestionType.Location:
                container.Children.Add(BuildLocation(question, existingValue));
                break;
            case QuestionType.Audio:
                container.Children.Add(BuildAudio(question, question.Id));
                break;
            case QuestionType.Consent:
                container.Children.Add(BuildConsent(question, existingValue));
                break;
        }

        // "Gravar áudio da resposta" (qualquer pergunta que não seja de mídia).
        if (question.HasAnswerAudio)
            container.Children.Add(BuildAudio(question, question.AudioKey, "Áudio da resposta"));

        // Aviso de validação (ex.: "Digite um e-mail válido"), atualizado a cada alteração.
        var error = new Label { FontSize = 13, TextColor = R("Danger"), IsVisible = false, Margin = new Thickness(4, -4, 0, 0) };
        container.Children.Add(error);
        if (runtime != null) runtime.ErrorLabel = error;

        return container;
    }

    /// <summary>Botões lado a lado; o escolhido fica verde (Sim/Não e escala Likert).</summary>
    private View BuildSegmented(Question question, List<QuestionOption> options, string? existingValue, bool compact = false)
    {
        var grid = new Grid { ColumnSpacing = compact ? 6 : 10 };
        var buttons = new List<Button>();

        void Paint(string? selected)
        {
            for (int i = 0; i < buttons.Count; i++)
            {
                bool on = options[i].Value == selected;
                buttons[i].BackgroundColor = on ? R("Green700") : R("White");
                buttons[i].TextColor = on ? R("White") : R("TextDark");
                buttons[i].BorderColor = on ? R("Green700") : R("CardStroke");
            }
        }

        for (int i = 0; i < options.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var opt = options[i];
            var button = new Button
            {
                Text = compact ? opt.Value : opt.Label,
                FontFamily = "OpenSansSemibold",
                FontSize = compact ? 15 : 15,
                BorderWidth = 1,
                CornerRadius = compact ? 22 : 24,
                HeightRequest = compact ? 44 : 48,
                Padding = new Thickness(0),
            };
            button.Clicked += (s, e) =>
            {
                SetAnswer(question.Id, opt.Value);
                Paint(opt.Value);
                ApplySkipLogic();
            };
            buttons.Add(button);
            grid.Add(button, i, 0);
        }

        Paint(existingValue);
        return grid;
    }

    private View BuildDate(Question question, string? existingValue)
    {
        var card = BuildCard();
        DateTime? current = DateTime.TryParseExact(existingValue, "yyyy-MM-dd", null,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

        var hint = new Label
        {
            Text = "Toque para escolher a data",
            TextColor = R("TextMuted"),
            FontSize = 13,
            IsVisible = current is null
        };
        var picker = new DatePicker
        {
            Date = current,
            Format = "dd/MM/yyyy",
            TextColor = R("TextDark"),
        };
        // Limites da validação também no calendário.
        if (Question.ParseIsoDate(question.Validation?.MinDate) is DateTime min) picker.MinimumDate = min;
        if (Question.ParseIsoDate(question.Validation?.MaxDate) is DateTime max) picker.MaximumDate = max;
        picker.DateSelected += (s, e) =>
        {
            if (e.NewDate is DateTime nd)
            {
                SetAnswer(question.Id, nd.ToString("yyyy-MM-dd"));
                hint.IsVisible = false;
                ApplySkipLogic();
            }
        };

        var clear = new Button
        {
            Text = "Limpar",
            Style = (Style)Application.Current!.Resources["PillButton"],
            VerticalOptions = LayoutOptions.Center
        };
        clear.Clicked += (s, e) =>
        {
            SetAnswer(question.Id, "");
            picker.Date = null;
            hint.IsVisible = true;
            ApplySkipLogic();
        };

        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 10
        };
        grid.Add(new VerticalStackLayout { Spacing = 2, Children = { picker, hint }, VerticalOptions = LayoutOptions.Center }, 0, 0);
        grid.Add(clear, 1, 0);
        card.Content = grid;
        return card;
    }

    private Border BuildCard() => new()
    {
        BackgroundColor = R("White"),
        Stroke = R("CardStroke"),
        StrokeThickness = 1,
        Padding = 14,
        StrokeShape = new RoundRectangle { CornerRadius = 18 }
    };

    /// <summary>Campo do texto de "Outro": ativo só quando a opção "Outro" está marcada.</summary>
    private Entry BuildOtherEntry(Question question, bool selected)
    {
        _answers.TryGetValue(question.OtherKey, out var text);
        var entry = new Entry
        {
            Placeholder = "Especifique",
            Text = text ?? "",
            TextColor = R("TextDark"),
            IsEnabled = selected,
            Opacity = selected ? 1 : 0.5,
            Margin = new Thickness(36, -4, 0, 4)
        };
        entry.TextChanged += (_, e) => SetAnswer(question.OtherKey, e.NewTextValue ?? "");
        return entry;
    }

    private void SetOtherState(Question question, Entry? entry, bool selected)
    {
        if (entry is null) return;
        entry.IsEnabled = selected;
        entry.Opacity = selected ? 1 : 0.5;
        if (selected)
        {
            if (!string.IsNullOrEmpty(entry.Text)) SetAnswer(question.OtherKey, entry.Text);
            entry.Focus();
        }
        else if (_answers.Remove(question.OtherKey))
        {
            MarkDirty();
        }
    }

    private View BuildSingleChoice(Question question, string? existingValue)
    {
        var card = BuildCard();
        var stack = new VerticalStackLayout();
        Entry? otherEntry = null;
        foreach (var opt in question.ChoiceOptions())
        {
            bool isOther = question.HasOther && opt.Value == question.EffectiveOtherValue;
            var radio = new RadioButton
            {
                Content = isOther ? opt.Label + ":" : opt.Label,
                GroupName = question.Id,
                TextColor = R("TextDark"),
                IsChecked = opt.Value == existingValue
            };
            radio.CheckedChanged += (s, e) =>
            {
                if (e.Value) SetAnswer(question.Id, opt.Value);
                if (isOther) SetOtherState(question, otherEntry, e.Value);
                ApplySkipLogic();
            };
            stack.Children.Add(radio);
            if (isOther)
            {
                otherEntry = BuildOtherEntry(question, opt.Value == existingValue);
                stack.Children.Add(otherEntry);
            }
        }
        card.Content = stack;
        return card;
    }

    private View BuildMultiChoice(Question question, string? existingValue)
    {
        var card = BuildCard();
        var stack = new VerticalStackLayout();
        var checks = new List<CheckBox>();
        var selectedValues = (existingValue ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var choices = question.ChoiceOptions();
        Entry? otherEntry = null;

        foreach (var opt in choices)
        {
            bool isOther = question.HasOther && opt.Value == question.EffectiveOtherValue;
            // Grid (e não HorizontalStackLayout) para o texto longo quebrar linha.
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = 8
            };
            var check = new CheckBox { IsChecked = selectedValues.Contains(opt.Value), Color = R("Green700") };
            check.CheckedChanged += (s, e) =>
            {
                var selected = new List<string>();
                for (int i = 0; i < checks.Count; i++)
                    if (checks[i].IsChecked) selected.Add(choices[i].Value);
                SetAnswer(question.Id, string.Join(";", selected));
                if (isOther) SetOtherState(question, otherEntry, e.Value);
                ApplySkipLogic();
            };
            checks.Add(check);
            row.Add(check, 0, 0);
            var label = new Label { Text = isOther ? opt.Label + ":" : opt.Label, TextColor = R("TextDark"), VerticalOptions = LayoutOptions.Center };
            // Tocar no texto também marca/desmarca (área de toque maior em campo).
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => check.IsChecked = !check.IsChecked;
            label.GestureRecognizers.Add(tap);
            row.Add(label, 1, 0);
            stack.Children.Add(row);
            if (isOther)
            {
                otherEntry = BuildOtherEntry(question, selectedValues.Contains(opt.Value));
                stack.Children.Add(otherEntry);
            }
        }
        card.Content = stack;
        return card;
    }

    private View BuildEntry(Question question, string? existingValue)
    {
        var card = BuildCard();
        var format = question.Validation?.TextFormat;
        var entry = new Entry
        {
            Placeholder = question.Type == QuestionType.Number ? "0"
                        : format == QuestionValidation.FormatEmail ? "nome@exemplo.com"
                        : format == QuestionValidation.FormatPhone ? "(69) 99999-9999" : "Digite aqui",
            TextColor = R("TextDark"),
            Text = existingValue ?? "",
            Keyboard = question.Type == QuestionType.Number ? Keyboard.Numeric
                     : format == QuestionValidation.FormatEmail ? Keyboard.Email
                     : format == QuestionValidation.FormatPhone ? Keyboard.Telephone : Keyboard.Default
        };
        entry.TextChanged += (s, e) => SetAnswer(question.Id, e.NewTextValue ?? "");

        View content = entry;
        if (question.Type == QuestionType.Number && !string.IsNullOrWhiteSpace(question.Unit))
        {
            var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
            grid.Add(entry, 0, 0);
            grid.Add(new Label { Text = question.Unit, TextColor = R("TextMuted"), FontSize = 15, VerticalOptions = LayoutOptions.Center }, 1, 0);
            content = grid;
        }
        else if (question.Validation?.MaxLength is int max)
        {
            content = WithCounter(entry, max, existingValue);
        }
        card.Content = content;
        return card;
    }

    /// <summary>Campo com contador "12/200" embaixo, à direita.</summary>
    private View WithCounter(InputView input, int max, string? existing)
    {
        var counter = new Label { FontSize = 12, TextColor = R("TextMuted"), HorizontalOptions = LayoutOptions.End };
        void Update(string? t)
        {
            var n = t?.Length ?? 0;
            counter.Text = $"{n}/{max}";
            counter.TextColor = n > max ? R("Danger") : R("TextMuted");
        }
        Update(existing);
        input.TextChanged += (_, e) => Update(e.NewTextValue);
        return new VerticalStackLayout { Spacing = 2, Children = { input, counter } };
    }

    private View BuildParagraph(Question question, string? existingValue)
    {
        var card = BuildCard();
        var editor = new Editor
        {
            Placeholder = "Digite aqui",
            TextColor = R("TextDark"),
            Text = existingValue ?? "",
            AutoSize = EditorAutoSizeOption.TextChanges,
            MinimumHeightRequest = 110
        };
        editor.TextChanged += (s, e) => SetAnswer(question.Id, e.NewTextValue ?? "");
        card.Content = question.Validation?.MaxLength is int max ? WithCounter(editor, max, existingValue) : editor;
        return card;
    }

    /// <summary>
    /// Lista suspensa: campo que abre a folha de opções do app. Com muitas opções, a folha tem "Pesquisar";
    /// lista encadeada mostra só os itens da opção escolhida na lista mãe.
    /// </summary>
    private View BuildDropdown(Question question, string? existingValue)
    {
        var label = new Label { FontSize = 15, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap };
        Question? parentQ = question.IsChainedList ? _form?.AllQuestions().FirstOrDefault(q => q.Id == question.ListParentId) : null;
        bool Waiting() => parentQ != null && string.IsNullOrEmpty(_answers.GetValueOrDefault(parentQ.Id));
        void Show(string? value)
        {
            var opt = string.IsNullOrEmpty(value) ? null : question.Options.FirstOrDefault(o => o.Value == value);
            label.Text = opt?.Label ?? (Waiting() ? $"Escolha antes: {Shorten(parentQ!.Text, 60)}" : "Escolher");
            label.TextColor = opt is null ? R("TextMuted") : R("TextDark");
        }
        Show(existingValue);

        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
        grid.Add(label, 0, 0);
        grid.Add(new Microsoft.Maui.Controls.Shapes.Path
        {
            Data = Icons.ChevronRight,
            Style = (Style)Application.Current!.Resources["Chevron"],
            Rotation = 90
        }, 1, 0);

        var field = new Border
        {
            BackgroundColor = R("White"),
            Stroke = R("CardStroke"),
            StrokeThickness = 1,
            Padding = new Thickness(16, 14),
            StrokeShape = new RoundRectangle { CornerRadius = 18 },
            Content = grid
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (Waiting())
            {
                await Sheets.AlertAsync("Escolha antes a outra lista",
                    $"As opções desta lista dependem da resposta de \"{Shorten(parentQ!.Text, 80)}\".", icon: Icons.Link);
                return;
            }
            var current = _answers.GetValueOrDefault(question.Id);
            var available = question.OptionsFor(_answers);
            string? key;
            if (available.Count >= Question.SearchThreshold || question.IsChainedList)
            {
                var parentLabel = parentQ?.LabelFor(_answers.GetValueOrDefault(parentQ.Id));
                key = await Sheets.PickAsync(question.Text, available.Select(o => new SheetOption(o.Value, o.Label)).ToList(),
                    current, allowClear: true, subtitle: parentQ is null ? null : $"Opções de: {parentLabel}");
            }
            else
            {
                var options = available.Select(o => new SheetOption(o.Value, o.Label) { Selected = o.Value == current }).ToList();
                if (!string.IsNullOrEmpty(current))
                    options.Add(new SheetOption("", "Limpar resposta", Icons.Close) { Group = " " });
                key = await Sheets.ChooseAsync(question.Text, options);
            }
            if (key is null || key == current) return;
            SetAnswer(question.Id, key);
            Show(key);
            ClearDependentLists(question.Id);
            ApplySkipLogic();
        };
        field.GestureRecognizers.Add(tap);
        return field;
    }

    private View BuildTime(Question question, string? existingValue)
    {
        var card = BuildCard();
        TimeSpan? current = TimeSpan.TryParseExact(existingValue, "hh\\:mm", null, out var t) ? t : null;

        var hint = new Label
        {
            Text = "Toque para escolher o horário",
            TextColor = R("TextMuted"),
            FontSize = 13,
            IsVisible = current is null
        };
        var picker = new TimePicker { Time = current, Format = "HH:mm", TextColor = R("TextDark") };
        picker.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName != nameof(TimePicker.Time) || picker.Time is not TimeSpan nt) return;
            SetAnswer(question.Id, nt.ToString("hh\\:mm"));
            hint.IsVisible = false;
            ApplySkipLogic();
        };

        var clear = new Button
        {
            Text = "Limpar",
            Style = (Style)Application.Current!.Resources["PillButton"],
            VerticalOptions = LayoutOptions.Center
        };
        clear.Clicked += (s, e) =>
        {
            SetAnswer(question.Id, "");
            picker.Time = null;
            hint.IsVisible = true;
            ApplySkipLogic();
        };

        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 10
        };
        grid.Add(new VerticalStackLayout { Spacing = 2, Children = { picker, hint }, VerticalOptions = LayoutOptions.Center }, 0, 0);
        grid.Add(clear, 1, 0);
        card.Content = grid;
        return card;
    }

    /// <summary>Classificação: estrelas, corações ou joinhas; tocar de novo no mesmo valor limpa.</summary>
    private View BuildRating(Question question, string? existingValue)
    {
        var card = BuildCard();
        int max = question.EffectiveRatingMax;
        var icon = question.EffectiveRatingIcon;
        int.TryParse(existingValue, out var value);

        var row = new HorizontalStackLayout { Spacing = max > 7 ? 0 : 4, HorizontalOptions = LayoutOptions.Center };
        var paths = new List<Microsoft.Maui.Controls.Shapes.Path>();
        var caption = new Label { FontSize = 13, TextColor = R("TextMuted"), HorizontalOptions = LayoutOptions.Center };

        void Paint(int v)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                bool on = i < v;
                paths[i].Data = icon switch
                {
                    Question.RatingHeart => on ? Icons.Heart : Icons.HeartOutline,
                    Question.RatingThumb => Icons.ThumbUp,
                    _ => on ? Icons.Star : Icons.StarOutline
                };
                paths[i].Fill = new SolidColorBrush(on ? (icon == Question.RatingHeart ? R("Danger") : icon == Question.RatingStar ? Color.FromArgb("#E8A317") : R("Green700"))
                                                       : (icon == Question.RatingThumb ? R("CardStroke") : R("TextMuted")));
            }
            caption.Text = v > 0 ? $"{v} de {max}" : "Toque para classificar";
        }

        double size = max > 7 ? 30 : 36;
        for (int i = 1; i <= max; i++)
        {
            int n = i;
            var path = new Microsoft.Maui.Controls.Shapes.Path { Aspect = Stretch.Uniform, WidthRequest = size, HeightRequest = size };
            paths.Add(path);
            var hit = new ContentView { Padding = new Thickness(4, 6), Content = path };
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                var cur = int.TryParse(_answers.GetValueOrDefault(question.Id), out var c) ? c : 0;
                var nv = cur == n ? 0 : n;
                SetAnswer(question.Id, nv == 0 ? "" : nv.ToString());
                Paint(nv);
                ApplySkipLogic();
            };
            hit.GestureRecognizers.Add(tap);
            row.Children.Add(hit);
        }
        Paint(value);
        card.Content = new VerticalStackLayout { Spacing = 4, Children = { row, caption } };
        return card;
    }

    /// <summary>Grade: cada linha com as colunas como botões (uma escolha ou várias).</summary>
    private View BuildGrid(Question question, string? existingValue)
    {
        bool multi = question.Type == QuestionType.CheckboxGrid;
        var map = Question.ParseGrid(existingValue);
        var stack = new VerticalStackLayout { Spacing = 10 };

        foreach (var row in question.GridRows())
        {
            var r = row;
            var card = BuildCard();
            card.Padding = new Thickness(14, 12);
            var pills = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            var buttons = new List<(QuestionOption Col, Border Pill, Label Text)>();

            void Paint()
            {
                var sel = map.GetValueOrDefault(r.Value) ?? new List<string>();
                foreach (var (col, pill, text) in buttons)
                {
                    bool on = sel.Contains(col.Value);
                    pill.BackgroundColor = on ? R("Green700") : R("White");
                    pill.Stroke = on ? R("Green700") : R("CardStroke");
                    text.TextColor = on ? R("White") : R("TextDark");
                }
            }

            foreach (var colOpt in question.Options)
            {
                var col = colOpt;
                var text = new Label { Text = col.Label, FontSize = 14, FontFamily = "OpenSansSemibold" };
                var pill = new Border
                {
                    StrokeThickness = 1,
                    StrokeShape = new RoundRectangle { CornerRadius = 18 },
                    Padding = new Thickness(14, 8),
                    Margin = new Thickness(0, 0, 8, 8),
                    Content = text
                };
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) =>
                {
                    var sel = map.GetValueOrDefault(r.Value) ?? new List<string>();
                    if (multi)
                    {
                        if (!sel.Remove(col.Value)) sel.Add(col.Value);
                        // Mantém a ordem das colunas.
                        sel = question.Options.Select(o => o.Value).Where(sel.Contains).ToList();
                    }
                    else sel = sel.Contains(col.Value) ? new List<string>() : new List<string> { col.Value };
                    if (sel.Count == 0) map.Remove(r.Value); else map[r.Value] = sel;
                    SetAnswer(question.Id, question.FormatGrid(map));
                    Paint();
                    ApplySkipLogic();
                };
                pill.GestureRecognizers.Add(tap);
                buttons.Add((col, pill, text));
                pills.Children.Add(pill);
            }
            Paint();

            card.Content = new VerticalStackLayout
            {
                Spacing = 10,
                Children = { new Label { Text = r.Label, FontSize = 15, FontFamily = "OpenSansSemibold", TextColor = R("TextDark") }, pills }
            };
            stack.Children.Add(card);
        }

        if (multi)
            stack.Children.Insert(0, new Label { Text = "Em cada linha, marque uma ou mais opções.", FontSize = 13, TextColor = R("TextMuted") });
        return stack;
    }

    private View BuildLikert(Question question, string? existingValue)
    {
        var wrapper = new VerticalStackLayout { Spacing = 6 };
        wrapper.Children.Add(BuildSegmented(question, question.ValueOptions(), existingValue, compact: true));

        var labels = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }
        };
        labels.Add(new Label { Text = $"{question.EffectiveLikertStart} = {question.EffectiveLikertMinLabel}", FontSize = 12, TextColor = R("TextMuted") }, 0, 0);
        labels.Add(new Label
        {
            Text = $"{question.EffectiveLikertPoints} = {question.EffectiveLikertMaxLabel}",
            FontSize = 12,
            TextColor = R("TextMuted"),
            HorizontalTextAlignment = TextAlignment.End
        }, 1, 0);
        wrapper.Children.Add(labels);
        return wrapper;
    }

    /// <summary>Mudou a resposta de uma lista mãe: apaga as respostas das listas que dependem dela (em todos os níveis).</summary>
    private void ClearDependentLists(string parentId)
    {
        if (_form is null) return;
        foreach (var child in _form.AllQuestions().Where(q => q.IsChainedList && q.ListParentId == parentId).ToList())
        {
            var value = _answers.GetValueOrDefault(child.Id);
            var stillValid = !string.IsNullOrEmpty(value) && child.OptionsFor(_answers).Any(o => o.Value == value);
            if (!stillValid && _answers.Remove(child.Id)) MarkDirty();

            // Atualiza o campo, se estiver na tela.
            var runtime = _currentControls.FirstOrDefault(r => ReferenceEquals(r.Question, child));
            if (runtime?.RootView != null)
            {
                var idx = QuestionsContainer.Children.IndexOf(runtime.RootView);
                var visible = runtime.RootView.IsVisible;
                var fresh = BuildQuestionView(child, runtime);
                fresh.IsVisible = visible;
                if (idx >= 0) QuestionsContainer.Children[idx] = fresh;
                runtime.RootView = fresh;
            }
            ClearDependentLists(child.Id);
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private void ApplySkipLogic()
    {
        foreach (var runtime in _currentControls)
        {
            var q = runtime.Question;
            if (string.IsNullOrEmpty(q.DependsOnQuestionId) || runtime.RootView is null) continue;

            bool shouldShow = q.IsVisible(_answers);

            if (shouldShow && !runtime.RootView.IsVisible && runtime.WasHidden)
            {
                // Voltou a aparecer depois de oculta: a resposta foi apagada, então recria os
                // controles para não mostrar marcações antigas que não estão mais gravadas.
                var idx = QuestionsContainer.Children.IndexOf(runtime.RootView);
                var fresh = BuildQuestionView(q, runtime);
                if (idx >= 0) QuestionsContainer.Children[idx] = fresh;
                runtime.RootView = fresh;
            }

            runtime.RootView.IsVisible = shouldShow;
            if (!shouldShow)
            {
                runtime.WasHidden = true;
                if (_answers.Remove(q.Id)) MarkDirty();
                if (q.HasOther && _answers.Remove(q.OtherKey)) MarkDirty();
                if (_answers.Remove(q.AudioKey)) MarkDirty();
                if (_answers.Remove(q.ConsentAtKey)) MarkDirty();
            }
        }

        UpdateNavState();
    }

    // ===================== Respostas e rascunho =====================

    private void SetAnswer(string questionId, string value)
    {
        if (_answers.TryGetValue(questionId, out var current) && current == value) return;
        _answers[questionId] = value;
        MarkDirty();
        UpdateNavState();
    }

    private void MarkDirty()
    {
        _dirty = true;
        if (!_isDraftMode) return; // edição de resposta finalizada: só salva no final

        // Salva alguns instantes depois da última alteração (evita gravar a cada tecla).
        _autoSaveCts?.Cancel();
        var cts = _autoSaveCts = new CancellationTokenSource();
        _ = Task.Delay(AutoSaveDelayMs, cts.Token).ContinueWith(t =>
        {
            // Volta para a thread da interface: _answers só é lido/alterado nela.
            if (!t.IsCanceled) MainThread.BeginInvokeOnMainThread(async () => await SaveDraftAsync());
        }, TaskScheduler.Default);
    }

    // Chaves que começam com "_" (localização/áudio da entrevista) não contam como resposta.
    private bool HasAnyAnswer => _answers.Any(kv => !kv.Key.StartsWith('_') && !string.IsNullOrWhiteSpace(kv.Value));

    /// <summary>Grava o rascunho (só no modo rascunho e se houver algo a salvar).</summary>
    private async Task SaveDraftAsync()
    {
        if (_form is null || !_isDraftMode || _leaving || _isPreview) return;

        await _saveLock.WaitAsync();
        try
        {
            if (!_dirty && _responseId.HasValue) return;
            if (!_responseId.HasValue && !HasAnyAnswer && !_forceSave) return; // nada preenchido ainda

            var draft = (_responseId.HasValue ? await DatabaseService.Instance.GetResponseAsync(_responseId.Value) : null)
                        ?? new SavedResponse
                        {
                            FormId = _form.Id,
                            RespondentName = AuthService.Instance.CurrentUserLabel,
                            CreatedAt = _createdAt
                        };

            draft.IsDraft = true;
            draft.FormVersion = _form.Version;
            draft.DraftBlockIndex = _blockIndex;
            draft.AnswersJson = JsonSerializer.Serialize(_answers);
            draft.UpdatedAt = DateTime.Now;

            _responseId = await DatabaseService.Instance.SaveResponseAsync(draft);
            _dirty = false;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task ConfirmExitAsync()
    {
        if (_leaving) return;

        if (_isPreview)
        {
            await StopAllMediaAsync(true);
            CleanupMedia(_answers);
            await LeaveAsync();
            return;
        }

        bool recording = AudioRecorder.Active != null;

        if (_isDraftMode)
        {
            // Nada preenchido: sai direto (e remove um rascunho vazio, se existir, com seus arquivos).
            if (!HasAnyAnswer && !recording && !_answers.ContainsKey(FormDefinition.InterviewAudioKey))
            {
                if (_responseId.HasValue) await DatabaseService.Instance.DeleteResponseAsync(_responseId.Value);
                await LeaveAsync();
                return;
            }

            var sair = await Sheets.ConfirmAsync("Sair do questionário?",
                "Suas respostas ficam salvas neste aparelho. Para continuar depois, toque no questionário em \"Continue de onde parou\", na tela inicial."
                + (recording ? "\n\nA gravação em andamento será parada e salva." : ""),
                "Sair", "Continuar preenchendo", icon: Icons.Save);
            if (!sair) return;

            await StopAllMediaAsync(true);
            _dirty = true;
            _forceSave = true;
            try { await SaveDraftAsync(); }
            finally { _forceSave = false; }
            CleanupMedia(_answers);
            await LeaveAsync();
            return;
        }

        // Editando resposta finalizada (mudou e voltou ao original = sem alteração).
        if (HasRealChanges() || recording)
        {
            var sair = await Sheets.ConfirmAsync("Descartar alterações?",
                "As alterações feitas nesta resposta ainda não foram salvas e serão perdidas.",
                "Descartar", "Continuar editando", destructive: true, icon: Icons.Undo);
            if (!sair) return;
        }
        await StopAllMediaAsync(true);
        CleanupMedia(_originalAnswers ?? new Dictionary<string, string>());
        await LeaveAsync();
    }

    private async Task LeaveAsync()
    {
        _leaving = true;
        _autoSaveCts?.Cancel();
        _interviewTimer?.Stop();
        AudioPlayer.Stop();
        await Shell.Current.GoToAsync("..");
    }

    // ===================== Navegação entre blocos =====================

    private async void OnProximoClicked(object? sender, EventArgs e)
    {
        if (_form is null) return;
        await StopQuestionRecordingAsync();

        foreach (var runtime in _currentControls)
        {
            if (runtime.RootView is { IsVisible: false }) continue;
            if (!runtime.Question.Required) continue;

            _answers.TryGetValue(runtime.Question.Id, out var value);
            if (!runtime.Question.IsAnswered(value))
            {
                await Sheets.AlertAsync("Resposta obrigatória", $"Responda: \"{runtime.Question.Text}\"");
                return;
            }
        }
        var invalid = InvalidAnswers();
        if (invalid.Count > 0)
        {
            await Sheets.AlertAsync("Verifique a resposta", $"\"{invalid[0].Question.Text}\"\n\n{invalid[0].Reason}", icon: Icons.Warning);
            return;
        }

        if (_blockIndex < _form.Blocks.Count - 1)
        {
            RenderBlock(_blockIndex + 1);
            _dirty = true;           // grava o novo bloco no rascunho
            await SaveDraftAsync();
        }
        else
        {
            await FinalizarAsync();
        }
    }

    private async void OnVoltarClicked(object? sender, EventArgs e)
    {
        if (_blockIndex <= 0) return;
        await StopQuestionRecordingAsync();
        RenderBlock(_blockIndex - 1);
        _dirty = true;
        await SaveDraftAsync();
    }

    /// <summary>Algum termo com "encerrar se não concordar" foi recusado?</summary>
    private bool IsRefusal => _form?.AllQuestions().Any(q => q.Type == QuestionType.Consent && !q.ContinueOnRefusal
                                                           && _answers.GetValueOrDefault(q.Id) == "nao") == true;

    private async Task FinalizarAsync()
    {
        if (_form is null) return;

        await StopAllMediaAsync(true);

        if (_isPreview)
        {
            _leaving = true;
            CleanupMedia(_answers);
            await Sheets.AlertAsync("Teste concluído",
                "Este foi um teste da pesquisa. Nenhuma resposta foi salva.");
            await Shell.Current.GoToAsync("..");
            return;
        }

        _autoSaveCts?.Cancel();
        await _saveLock.WaitAsync();
        try
        {
            var answersJson = JsonSerializer.Serialize(_answers);

            if (!_isDraftMode && _responseId.HasValue)
            {
                // Edição de resposta finalizada.
                var existing = await DatabaseService.Instance.GetResponseAsync(_responseId.Value);
                if (existing != null)
                {
                    bool wasSynced = existing.SyncedAt.HasValue;
                    existing.AnswersJson = answersJson;
                    existing.FormVersion = _form.Version;
                    existing.Refused = IsRefusal;
                    existing.SyncedAt = null; // volta a ficar pendente de sincronização
                    existing.UpdatedAt = DateTime.Now;
                    await DatabaseService.Instance.SaveResponseAsync(existing);
                    CleanupMedia(_answers);

                    var mensagem = wasSynced
                        ? "As alterações foram salvas neste dispositivo. Como esta resposta já tinha sido sincronizada antes, ela voltou ao status \"Pendente\" — sincronize novamente para atualizar os dados."
                        : "As alterações foram salvas com sucesso neste dispositivo.";

                    _dirty = false;
                    _leaving = true;
                    await Sheets.AlertAsync("Alterações salvas", mensagem);
                    await Shell.Current.GoToAsync("..");
                    return;
                }
            }

            // Novo questionário ou rascunho: vira resposta finalizada.
            var response = (_responseId.HasValue ? await DatabaseService.Instance.GetResponseAsync(_responseId.Value) : null)
                           ?? new SavedResponse
                           {
                               FormId = _form.Id,
                               RespondentName = AuthService.Instance.CurrentUserLabel
                           };

            response.AnswersJson = answersJson;
            response.FormVersion = _form.Version;
            response.IsDraft = false;
            response.Refused = IsRefusal;
            response.DraftBlockIndex = 0;
            response.CreatedAt = DateTime.Now; // data da coleta = quando foi finalizada
            response.UpdatedAt = DateTime.Now;
            _responseId = await DatabaseService.Instance.SaveResponseAsync(response);
            CleanupMedia(_answers);

            _dirty = false;
            _leaving = true;
        }
        finally
        {
            _saveLock.Release();
        }

        await Sheets.AlertAsync("Resposta salva", "O questionário foi salvo com sucesso neste dispositivo.");
        await Shell.Current.GoToAsync("..");
    }
}
