using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace MilaCollect.Views;

/// <summary>
/// Edita uma pergunta em cartão, no estilo do Google Forms (recebida por QuestionEditorSession.Current).
/// Texto e tipo no topo, opções no corpo e, no rodapé, "Obrigatória" e o menu com descrição, validação,
/// condição, código da variável e subitem. Só grava em "Concluir".
/// </summary>
public partial class QuestionEditorPage : ContentPage
{
    private QuestionEditorSession? _session;
    private Question _q = new();
    private bool _autoId;
    private bool _initialized;
    private bool _showDescription;
    private bool _conditionOn;
    private bool _validationOn;

    // Opções/linhas criadas nesta edição: o código acompanha o rótulo. As antigas mantêm o código (dados já coletados).
    private readonly HashSet<QuestionOption> _newOptions = new();
    private readonly HashSet<QuestionOption> _newRows = new();

    // Condição "Mostrar apenas se" em edição.
    private Question? _condSource;
    private bool _condNotEquals;
    private string? _condValue;

    // Validação em edição (campos montados conforme o tipo).
    private string? _valFormat;
    private int? _valDecimals;
    private Entry? _valMaxLength, _valMin, _valMax, _valMinSel, _valMaxSel, _valMinDate, _valMaxDate, _valUnit;

    public QuestionEditorPage()
    {
        InitializeComponent();
        Body.SizeChanged += (_, _) => Layouts.CenterContent(Body, 16);
    }

    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_initialized) return;
        _initialized = true;

        _session = QuestionEditorSession.Current;
        if (_session is null)
        {
            _ = Shell.Current.GoToAsync("..");
            return;
        }

        _q = _session.Working;
        _q.Rows ??= new();
        _autoId = _session.IsNew || string.IsNullOrEmpty(_q.Id);
        if (_session.IsNew)
        {
            foreach (var o in _q.Options) _newOptions.Add(o);
            foreach (var o in _q.Rows) _newRows.Add(o);
        }
        UpdateTitle();

        TextEditor.Text = _q.Text;
        NoteEditor.Text = _q.Note;
        _showDescription = !string.IsNullOrWhiteSpace(_q.Note);
        DescriptionPanel.IsVisible = _showDescription;
        RequiredSwitch.IsToggled = _q.Required;

        PointsStepper.Maximum = Math.Max(10, _q.EffectiveLikertPoints);
        PointsStepper.Value = _q.EffectiveLikertPoints;
        MinLabelEntry.Text = _q.EffectiveLikertMinLabel;
        MaxLabelEntry.Text = _q.EffectiveLikertMaxLabel;
        UpdatePointsLabel();

        RatingStepper.Value = _q.EffectiveRatingMax;
        UpdateRatingFields();

        if (_autoId) GenerateId();

        _valFormat = _q.Validation?.TextFormat;
        _valDecimals = _q.Validation?.Decimals;
        _validationOn = (_q.Validation is { IsEmpty: false } || !string.IsNullOrWhiteSpace(_q.Unit)) && SupportsValidation;

        EnsureFirstOption();
        SetupCondition();
        UpdateTypeField();
        UpdateTypeSections();
        RenderOptions();
        RenderRows();
        RenderChips();
        BuildValidationFields();

        if (_session.IsNew) TextEditor.Focus();
    }

    private void UpdateTitle()
    {
        if (_session is null) return;
        Title = _q.IsFollowUp ? (_session.IsNew ? "Novo subitem" : "Subitem")
              : _session.IsNew ? $"Nova pergunta ({_session.Number})" : $"Pergunta {_session.Number}";
    }

    // ===================== Texto, tipo e código =====================

    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        _q.Text = e.NewTextValue ?? "";
        if (_autoId) GenerateId();
    }

    private void GenerateId()
    {
        var slug = Slug.Make(_q.Text, 20, '_', 3);
        // Subitem usa o número da pergunta principal (anterior), ex.: q17_outros.
        var n = _session?.Number ?? 1;
        if (_q.IsFollowUp) n = Math.Max(1, n - 1);
        var baseId = $"q{n}" + (slug.Length > 0 ? "_" + slug : "");
        _q.Id = Slug.Unique(baseId, _session?.OtherIds ?? new HashSet<string>());
        RenderChips();
    }

    private async void OnTypeFieldTapped(object? sender, TappedEventArgs e)
    {
        var type = await QuestionTypeCatalog.ChooseAsync(_q.Type);
        if (type is null || type == _q.Type) return;
        ReadValidationFields(); // guarda o que já foi digitado
        _q.Type = type.Value;
        if (_q.Type == QuestionType.Audio)
            await Sheets.AlertAsync("Pergunta de áudio", QuestionEditorPage.ConsentReminder, icon: Icons.Mic);
        if (_q.Type == QuestionType.Consent)
        {
            if (string.IsNullOrWhiteSpace(TextEditor.Text)) TextEditor.Text = "Termo de Consentimento Livre e Esclarecido (TCLE)";
            RequiredSwitch.IsToggled = true;
        }
        EnsureFirstOption();
        UpdateTypeField();
        UpdateTypeSections();
        RenderOptions();
        RenderRows();
        if (!SupportsValidation) _validationOn = false;
        BuildValidationFields();
    }

    /// <summary>Como no Forms: pergunta de escolha começa com a "Opção 1" pronta para digitar (grade: linha e coluna).</summary>
    private void EnsureFirstOption()
    {
        if (_q.HasOptions && _q.Options.Count == 0)
        {
            var opt = new QuestionOption();
            _q.Options.Add(opt);
            _newOptions.Add(opt);
            opt.Value = MakeCode(_q.Options, opt, "op");
        }
        if (_q.IsGrid && _q.GridRows().Count == 0)
        {
            var row = new QuestionOption();
            _q.Rows!.Add(row);
            _newRows.Add(row);
            row.Value = MakeCode(_q.Rows, row, "linha");
        }
    }

    private void UpdateTypeField()
    {
        TypeIcon.Data = QuestionTypeCatalog.IconFor(_q.Type);
        TypeLabel.Text = Question.TypeLabel(_q.Type);
    }

    private void UpdateTypeSections()
    {
        OptionsPanel.IsVisible = _q.HasOptions;
        OptionsHeader.IsVisible = _q.IsGrid;
        RowsPanel.IsVisible = _q.IsGrid;
        LikertPanel.IsVisible = _q.Type == QuestionType.Likert;
        RatingPanel.IsVisible = _q.Type == QuestionType.Rating;
        RenderMediaPanel();
        RenderConsentPanel();

        var preview = _q.Type switch
        {
            QuestionType.Text => "Texto de resposta curta",
            QuestionType.Paragraph => "Texto de resposta longa",
            QuestionType.Number => "Número (aceita decimais)",
            QuestionType.Date => "Dia, mês e ano",
            QuestionType.Time => "Hora e minuto (hh:mm)",
            QuestionType.YesNo => "Botões Sim e Não",
            QuestionType.Photo => "Foto tirada com a câmera do aparelho",
            QuestionType.Location => "Latitude, longitude e precisão, pelo GPS (funciona sem internet)",
            QuestionType.Audio => "Gravação pelo microfone (.m4a)",
            QuestionType.Consent => "Cartão com \"Ler o termo completo\" e o marcador \"Li e concordo com os termos da pesquisa\"",
            _ => ""
        };
        AnswerPreview.Text = preview;
        AnswerPreview.IsVisible = preview.Length > 0;

        bool other = _q.SupportsOther && !_q.AllowOther;
        AddOtherLabel.IsVisible = AddOtherSeparator.IsVisible = other;
    }

    // ===================== Escala linear e classificação =====================

    private void OnPointsChanged(object? sender, ValueChangedEventArgs e) => UpdatePointsLabel();

    private void UpdatePointsLabel()
    {
        var n = (int)PointsStepper.Value;
        var start = _q.EffectiveLikertStart;
        PointsLabel.Text = $"De {start} a {n}";
        LikertStartLabel.Text = $"Começa em {start}";
        MinLabelCaption.Text = $"Rótulo do {start}";
        MaxLabelCaption.Text = $"Rótulo do {n}";
    }

    private async void OnLikertStartTapped(object? sender, TappedEventArgs e)
    {
        var key = await Sheets.ChooseAsync("A escala começa em", new[]
        {
            new SheetOption("0", "0", Icons.LinearScale, "Ex.: de 0 a 10 (nota)") { Selected = _q.EffectiveLikertStart == 0 },
            new SheetOption("1", "1", Icons.LinearScale, "Ex.: de 1 a 5 (concordância)") { Selected = _q.EffectiveLikertStart == 1 },
        });
        if (key is null) return;
        _q.LikertStart = key == "0" ? 0 : null;
        UpdatePointsLabel();
    }

    private void OnRatingMaxChanged(object? sender, ValueChangedEventArgs e) => UpdateRatingFields();

    private static string RatingIconName(string icon) => icon switch
    {
        Question.RatingHeart => "Coração",
        Question.RatingThumb => "Joinha",
        _ => "Estrela"
    };

    private static Geometry RatingIconGeometry(string icon) => icon switch
    {
        Question.RatingHeart => Icons.Heart,
        Question.RatingThumb => Icons.ThumbUp,
        _ => Icons.Star
    };

    private void UpdateRatingFields()
    {
        var icon = _q.EffectiveRatingIcon;
        RatingIconPath.Data = RatingIconGeometry(icon);
        RatingIconLabel.Text = $"Ícone: {RatingIconName(icon)}";
        RatingMaxLabel.Text = $"De 1 a {(int)RatingStepper.Value}";
    }

    private async void OnRatingIconTapped(object? sender, TappedEventArgs e)
    {
        var current = _q.EffectiveRatingIcon;
        var key = await Sheets.ChooseAsync("Ícone da classificação",
            new[] { Question.RatingStar, Question.RatingHeart, Question.RatingThumb }
                .Select(k => new SheetOption(k, RatingIconName(k), RatingIconGeometry(k)) { Selected = k == current }));
        if (key is null) return;
        _q.RatingIcon = key == Question.RatingStar ? null : key;
        UpdateRatingFields();
    }

    // ===================== Selos do rodapé =====================

    private void RenderChips()
    {
        if (ChipsPanel is null) return;
        ChipsPanel.Children.Clear();
        AddChip(_q.Id, Icons.Code, async () => await EditCodeAsync());
        if (_q.IsFollowUp) AddChip("Subitem", Icons.SubItem, () => { ToggleFollowUp(); return Task.CompletedTask; });
        if (_q.HasAnswerAudio) AddChip("Áudio", Icons.Mic, ToggleAnswerAudioAsync);
    }

    private void AddChip(string text, Geometry icon, Func<Task> onTap)
    {
        var chip = new Border
        {
            Style = S("Chip"),
            Margin = new Thickness(0, 2, 6, 2),
            Content = new HorizontalStackLayout
            {
                Spacing = 4,
                Children =
                {
                    new Path { Data = icon, Style = S("Icon"), WidthRequest = 12, HeightRequest = 12, Fill = new SolidColorBrush(R("Green800")) },
                    new Label { Text = text, Style = S("ChipLabel"), MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation, MaximumWidthRequest = 170 }
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await onTap();
        chip.GestureRecognizers.Add(tap);
        ChipsPanel.Children.Add(chip);
    }

    // ===================== Menu ⋮ =====================

    private bool SupportsValidation => _q.Type is QuestionType.Text or QuestionType.Paragraph or QuestionType.Number
                                                 or QuestionType.MultiChoice or QuestionType.Date;

    private string ValidationDescription => _q.Type switch
    {
        QuestionType.Text => "E-mail, telefone ou número máximo de caracteres",
        QuestionType.Paragraph => "Número máximo de caracteres",
        QuestionType.Number => "Mínimo, máximo, casas decimais e unidade",
        QuestionType.MultiChoice => "Quantas opções marcar (mínimo e máximo)",
        QuestionType.Date => "Data mínima e máxima",
        _ => "Não disponível para este tipo"
    };

    private async void OnMoreTapped(object? sender, TappedEventArgs e)
    {
        var canCondition = Candidates.Count > 0;
        var options = new List<SheetOption>
        {
            new("descricao", "Descrição", Icons.Description, "Texto de apoio abaixo da pergunta") { Selected = _showDescription },
        };
        if (SupportsValidation)
            options.Add(new("validacao", "Validação de resposta", Icons.Rule, ValidationDescription) { Selected = _validationOn });
        options.Add(new("condicao", "Mostrar apenas se…", Icons.Filter,
            canCondition ? "Depende da resposta de uma pergunta anterior" : "Disponível a partir da segunda pergunta") { Selected = _conditionOn });
        if (_q.SupportsAnswerAudio)
            options.Add(new("audio", "Gravar áudio da resposta", Icons.Mic, "Botão para gravar a fala do entrevistado") { Selected = _q.RecordAudio });
        if (_q.Type == QuestionType.Dropdown)
        {
            options.Add(new("lista_mae", "Depende de outra lista", Icons.Link,
                _q.IsChainedList ? $"Lista mãe: {_q.ListParentId}" : "Ex.: Município depende do Estado") { Selected = _q.IsChainedList });
            options.Add(new("colar", "Colar opções", Icons.Paste, _q.IsChainedList ? "Uma por linha, no formato mãe;item" : "Uma opção por linha"));
            options.Add(new("importar", "Importar de CSV/XLSX", Icons.Upload, "Mesmo formato do colar"));
            options.Add(new("ibge", "Lista pronta: Estados e municípios", Icons.LocationOn, "IBGE: 27 UFs e 5.571 municípios, encadeados"));
        }
        options.Add(new("codigo", "Código da variável", Icons.Code, $"{_q.Id}  ·  nome da coluna na planilha"));
        options.Add(new("subitem", "Subitem da pergunta anterior", Icons.SubItem, "Ex.: \"Outros, especificar\". Não recebe número") { Selected = _q.IsFollowUp });

        switch (await Sheets.ChooseAsync("Mais opções", options))
        {
            case "descricao":
                _showDescription = !_showDescription;
                DescriptionPanel.IsVisible = _showDescription;
                if (_showDescription) NoteEditor.Focus();
                break;
            case "validacao":
                if (_validationOn) RemoveValidation();
                else
                {
                    _validationOn = true;
                    BuildValidationFields();
                }
                break;
            case "condicao":
                if (!canCondition) return;
                if (_conditionOn) RemoveCondition();
                else
                {
                    _conditionOn = true;
                    ConditionCard.IsVisible = true;
                    if (_condSource is null) { _condSource = Candidates[^1]; _condValue = null; }
                    UpdateConditionFields();
                }
                break;
            case "codigo":
                await EditCodeAsync();
                break;
            case "lista_mae":
                await ChooseListParentAsync();
                break;
            case "colar":
                await PasteOptionsAsync();
                break;
            case "importar":
                await ImportOptionsAsync();
                break;
            case "ibge":
                await UseIbgeListAsync();
                break;
            case "audio":
                await ToggleAnswerAudioAsync();
                break;
            case "subitem":
                ToggleFollowUp();
                break;
        }
    }

    private void ToggleFollowUp()
    {
        _q.IsFollowUp = !_q.IsFollowUp;
        if (_autoId && _session != null) GenerateId();
        UpdateTitle();
        RenderChips();
    }

    private async Task EditCodeAsync()
    {
        var value = await Sheets.PromptAsync("Código da variável",
            "Nome da coluna na planilha. Só letras minúsculas, números e _.", "Salvar", _q.Id, "ex.: q5_idade", 60);
        if (value is null) return;
        var clean = Slug.SanitizeCode(value);
        if (!FormValidator.IsValidCode(clean))
        {
            await Sheets.AlertAsync("Código inválido", "Use só letras minúsculas, números e _.");
            return;
        }
        if (_session?.OtherIds.Contains(clean) == true)
        {
            await Sheets.AlertAsync("Código repetido", $"O código \"{clean}\" já é usado em outra pergunta.");
            return;
        }
        _autoId = false; // o usuário assumiu o código
        _q.Id = clean;
        RenderChips();
        RenderOptions();
    }

    // ===================== Opções, colunas e linhas =====================

    private void RenderOptions()
    {
        OptionsContainer.Children.Clear();
        RenderListTools();
        if (!_q.HasOptions) return;
        if (IsLargeList)
            OptionsContainer.Children.Add(BuildLargeListSummary());
        else
            for (int i = 0; i < _q.Options.Count; i++)
                OptionsContainer.Children.Add(BuildItemRow(_q.Options, _newOptions, i, isRow: false));
        if (_q.HasOther)
            OptionsContainer.Children.Add(BuildOtherRow());
        UpdateTypeSections();
    }

    private void RenderRows()
    {
        RowsContainer.Children.Clear();
        if (!_q.IsGrid) return;
        for (int i = 0; i < _q.Rows!.Count; i++)
            RowsContainer.Children.Add(BuildItemRow(_q.Rows, _newRows, i, isRow: true));
    }

    /// <summary>Marcador à esquerda: círculo (escolha única), quadrado (caixas) ou o número da linha (grade).</summary>
    private View Marker(bool isRow, int index)
    {
        if (isRow)
            return new Label
            {
                Text = $"{index + 1}.",
                WidthRequest = 22,
                FontSize = 14,
                TextColor = R("TextMuted"),
                VerticalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 0, 0, 14)
            };
        if (_q.Type == QuestionType.Dropdown)
            return new Label
            {
                Text = $"{index + 1}.",
                WidthRequest = 22,
                FontSize = 14,
                TextColor = R("TextMuted"),
                VerticalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 0, 0, 14)
            };
        return new Border
        {
            WidthRequest = 18,
            HeightRequest = 18,
            Stroke = R("TextMuted"),
            StrokeThickness = 2,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new RoundRectangle { CornerRadius = _q.Type is QuestionType.MultiChoice or QuestionType.CheckboxGrid ? 3 : 9 },
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 0, 4, 14)
        };
    }

    private View BuildItemRow(List<QuestionOption> list, HashSet<QuestionOption> newSet, int index, bool isRow)
    {
        var opt = list[index];
        string noun = isRow ? "Linha" : _q.IsGrid ? "Coluna" : "Opção";

        var code = new Label { FontSize = 11, TextColor = R("TextMuted") };
        var entry = new Entry
        {
            Text = opt.Label,
            Placeholder = $"{noun} {index + 1}",
            TextColor = R("TextDark"),
            FontSize = 15
        };

        void ShowCode() => SetCodeLabel(code, list, opt, noun);
        ShowCode();
        if (!isRow && _q.IsChainedList)
        {
            // Lista encadeada: tocar na linha do código escolhe a que item da lista mãe a opção pertence.
            var parentTap = new TapGestureRecognizer();
            parentTap.Tapped += async (_, _) =>
            {
                if (await ChooseOptionParentAsync(opt)) ShowCode();
            };
            code.GestureRecognizers.Add(parentTap);
            code.Padding = new Thickness(0, 2, 0, 6);
        }
        entry.TextChanged += (_, e) =>
        {
            opt.Label = e.NewTextValue ?? "";
            if (newSet.Contains(opt)) opt.Value = MakeCode(list, opt, isRow ? "linha" : "op");
            ShowCode();
        };
        entry.Unfocused += (_, _) => RefreshDuplicateWarnings(list, isRow ? RowsContainer : OptionsContainer, noun);

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6
        };
        Action rerender = isRow ? RenderRows : RenderOptions;
        row.Add(Marker(isRow, index), 0, 0);
        row.Add(new VerticalStackLayout { Spacing = 0, Children = { entry, code } }, 1, 0);
        row.Add(SmallIcon(Icons.ArrowUp, index > 0, () => Move(list, index, -1, rerender)), 2, 0);
        row.Add(SmallIcon(Icons.ArrowDown, index < list.Count - 1, () => Move(list, index, 1, rerender)), 3, 0);
        row.Add(SmallIcon(Icons.Close, true, () => RemoveItem(list, newSet, index, noun, rerender)), 4, 0);
        return row;
    }

    /// <summary>Linha do "Outro": rótulo editável e a coluna onde vai o texto digitado.</summary>
    private View BuildOtherRow()
    {
        var label = new Label
        {
            Text = $"{_q.EffectiveOtherLabel}…",
            FontSize = 15,
            FontAttributes = FontAttributes.Italic,
            TextColor = R("TextDark"),
            Padding = new Thickness(4, 10, 0, 0)
        };
        var info = new Label
        {
            Text = $"código: {_q.EffectiveOtherValue}  ·  texto na coluna {_q.OtherKey}",
            FontSize = 11,
            TextColor = R("TextMuted"),
            Padding = new Thickness(4, 0, 0, 0)
        };
        var stack = new VerticalStackLayout { Spacing = 2, Padding = new Thickness(0, 0, 0, 8), Children = { label, info } };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await EditOtherAsync();
        stack.GestureRecognizers.Add(tap);

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 6
        };
        row.Add(Marker(false, _q.Options.Count), 0, 0);
        row.Add(stack, 1, 0);
        row.Add(SmallIcon(Icons.Close, true, RemoveOther), 2, 0);
        return row;
    }

    private async Task EditOtherAsync()
    {
        var label = await Sheets.PromptAsync("Opção \"Outro\"",
            "Texto da opção. Quem marcar digita a resposta, gravada numa coluna própria.", "Salvar",
            _q.EffectiveOtherLabel, "Outro", 60);
        if (label is null) return;
        _q.OtherLabel = string.IsNullOrWhiteSpace(label) || label == Question.DefaultOtherLabel ? null : label.Trim();
        RenderOptions();
    }

    private Border SmallIcon(Geometry icon, bool enabled, Action action)
    {
        var border = new Border
        {
            Style = S("IconButton"),
            WidthRequest = 34,
            Opacity = enabled ? 1 : 0.3,
            Content = new Path
            {
                Data = icon,
                Style = S("Icon"),
                WidthRequest = 18,
                HeightRequest = 18,
                Fill = new SolidColorBrush(R("TextMuted"))
            }
        };
        if (enabled)
        {
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => action();
            border.GestureRecognizers.Add(tap);
        }
        return border;
    }

    private static string NormalizeLabel(string? s) => Slug.Make(s ?? "", 200);

    private bool IsDuplicateLabel(List<QuestionOption> list, QuestionOption opt)
    {
        var key = NormalizeLabel(opt.Label);
        if (key.Length == 0) return false;
        if (ReferenceEquals(list, _q.Options) && _q.HasOther && key == NormalizeLabel(_q.EffectiveOtherLabel)) return true;
        // Lista encadeada: o mesmo nome pode existir em itens diferentes da lista mãe (ex.: municípios homônimos).
        bool chained = ReferenceEquals(list, _q.Options) && _q.IsChainedList;
        return list.Any(o => !ReferenceEquals(o, opt) && (!chained || o.Parent == opt.Parent) && NormalizeLabel(o.Label) == key);
    }

    private void RefreshDuplicateWarnings(List<QuestionOption> list, Layout container, string noun)
    {
        // Atualiza só os avisos (sem recriar as linhas, para não perder o foco).
        for (int i = 0; i < list.Count && i < container.Children.Count; i++)
        {
            if (container.Children[i] is Grid g && g.Children.ElementAtOrDefault(1) is VerticalStackLayout v
                && v.Children.ElementAtOrDefault(1) is Label code)
            {
                SetCodeLabel(code, list, list[i], noun);
            }
        }
    }

    private string MakeCode(List<QuestionOption> list, QuestionOption opt, string prefix)
    {
        var others = list.Where(o => !ReferenceEquals(o, opt)).Select(o => o.Value).ToHashSet();
        if (ReferenceEquals(list, _q.Options) && _q.HasOther) others.Add(_q.EffectiveOtherValue);
        var baseCode = Slug.Make(opt.Label, 30);
        if (baseCode.Length == 0) baseCode = $"{prefix}{list.IndexOf(opt) + 1}";
        return Slug.Unique(baseCode, others);
    }

    private async void OnAddOptionTapped(object? sender, TappedEventArgs e)
    {
        if (IsLargeList)
        {
            await AddOptionByPromptAsync();
            return;
        }
        var opt = new QuestionOption();
        if (_q.IsChainedList) opt.Parent = _q.Options.LastOrDefault()?.Parent;
        _q.Options.Add(opt);
        _newOptions.Add(opt);
        opt.Value = MakeCode(_q.Options, opt, "op");
        RenderOptions();
        FocusLast(OptionsContainer, _q.Options.Count - 1);
    }

    private void OnAddRowTapped(object? sender, TappedEventArgs e)
    {
        var row = new QuestionOption();
        _q.Rows!.Add(row);
        _newRows.Add(row);
        row.Value = MakeCode(_q.Rows, row, "linha");
        RenderRows();
        FocusLast(RowsContainer, _q.Rows.Count - 1);
    }

    private static void FocusLast(Layout container, int index)
    {
        if (container.Children.ElementAtOrDefault(index) is Grid g && g.Children.ElementAtOrDefault(1) is VerticalStackLayout v
            && v.Children.FirstOrDefault() is Entry entry)
            entry.Focus();
    }

    private void OnAddOtherTapped(object? sender, TappedEventArgs e)
    {
        if (!_q.SupportsOther) return;
        _q.AllowOther = true;
        // Código "outro" livre? Senão, gera outro (ex.: "outro_2").
        var used = _q.Options.Select(o => o.Value).ToHashSet();
        if (used.Contains(_q.EffectiveOtherValue))
            _q.OtherValue = Slug.Unique(Question.DefaultOtherValue, used);
        RenderOptions();
    }

    private async void RemoveOther()
    {
        if (!_session!.IsNew && _session.OriginalHadOther &&
            !await Sheets.ConfirmAsync("Remover \"Outro\"",
                "Se a pesquisa já tiver respostas, remover o \"Outro\" cria uma nova versão do questionário.",
                "Remover", destructive: true, icon: Icons.Delete))
            return;
        _q.AllowOther = false;
        RenderOptions();
    }

    private static void Move(List<QuestionOption> list, int index, int delta, Action rerender)
    {
        var target = index + delta;
        if (target < 0 || target >= list.Count) return;
        (list[index], list[target]) = (list[target], list[index]);
        rerender();
    }

    private async void RemoveItem(List<QuestionOption> list, HashSet<QuestionOption> newSet, int index, string noun, Action rerender)
    {
        var opt = list[index];
        if (!newSet.Contains(opt) && !_session!.IsNew &&
            !await Sheets.ConfirmAsync($"Excluir {noun.ToLowerInvariant()}",
                $"Excluir \"{opt.Label}\"? Se a pesquisa já tiver respostas, isso cria uma nova versão do questionário.",
                "Excluir", destructive: true, icon: Icons.Delete))
            return;
        list.RemoveAt(index);
        rerender();
    }

    // ===================== Validação =====================

    private void OnRemoveValidationTapped(object? sender, TappedEventArgs e) => RemoveValidation();

    private void RemoveValidation()
    {
        _validationOn = false;
        _valFormat = null;
        _valDecimals = null;
        _q.Validation = null;
        _q.Unit = null;
        BuildValidationFields();
    }

    /// <summary>Guarda em _q.Validation o que está nos campos (antes de trocar o tipo ou remontar).</summary>
    private void ReadValidationFields()
    {
        if (!_validationOn) return;
        _q.Validation ??= new QuestionValidation();
        var v = _q.Validation;
        if (_valMaxLength != null) v.MaxLength = ParseInt(_valMaxLength.Text);
        if (_valMin != null) v.Min = ParseDouble(_valMin.Text);
        if (_valMax != null) v.Max = ParseDouble(_valMax.Text);
        if (_valMinSel != null) v.MinSelected = ParseInt(_valMinSel.Text);
        if (_valMaxSel != null) v.MaxSelected = ParseInt(_valMaxSel.Text);
        if (_valMinDate != null) v.MinDate = ParseBrDate(_valMinDate.Text);
        if (_valMaxDate != null) v.MaxDate = ParseBrDate(_valMaxDate.Text);
        if (_valUnit != null) _q.Unit = string.IsNullOrWhiteSpace(_valUnit.Text) ? null : _valUnit.Text.Trim();
    }

    private static int? ParseInt(string? s) => int.TryParse((s ?? "").Trim(), out var n) ? n : null;
    private static double? ParseDouble(string? s) => Question.TryParseNumber(s, out var n) ? n : null;

    private static string? ParseBrDate(string? s) =>
        DateTime.TryParseExact((s ?? "").Trim(), new[] { "dd/MM/yyyy", "d/M/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd") : null;

    private static string BrDate(string? iso) => Question.ParseIsoDate(iso) is DateTime d ? d.ToString("dd/MM/yyyy") : "";

    private void BuildValidationFields()
    {
        ValidationFields.Children.Clear();
        _valMaxLength = _valMin = _valMax = _valMinSel = _valMaxSel = _valMinDate = _valMaxDate = _valUnit = null;
        ValidationCard.IsVisible = _validationOn && SupportsValidation;
        if (!ValidationCard.IsVisible) return;

        var v = _q.Validation ?? new QuestionValidation();
        ValidationTitle.Text = _q.Type == QuestionType.Number ? "Validação e unidade" : "Validação de resposta";

        switch (_q.Type)
        {
            case QuestionType.Text:
                ValidationFields.Children.Add(SelectField(FormatCaption(), async () => await ChooseFormatAsync()));
                ValidationFields.Children.Add(Field("Máximo de caracteres", _valMaxLength = NumberEntry(v.MaxLength?.ToString(), "sem limite")));
                break;
            case QuestionType.Paragraph:
                ValidationFields.Children.Add(Field("Máximo de caracteres", _valMaxLength = NumberEntry(v.MaxLength?.ToString(), "sem limite")));
                break;
            case QuestionType.Number:
                ValidationFields.Children.Add(Pair(
                    Field("Mínimo", _valMin = NumberEntry(v.Min is double a ? Question.FormatNumber(a) : null, "sem limite", true)),
                    Field("Máximo", _valMax = NumberEntry(v.Max is double b ? Question.FormatNumber(b) : null, "sem limite", true))));
                ValidationFields.Children.Add(SelectField(DecimalsCaption(), async () => await ChooseDecimalsAsync()));
                ValidationFields.Children.Add(Field("Unidade (aparece ao lado do campo)",
                    _valUnit = new Entry { Text = _q.Unit, Placeholder = "ex.: kg, ha, anos", TextColor = R("TextDark") }));
                break;
            case QuestionType.MultiChoice:
                ValidationFields.Children.Add(Pair(
                    Field("Marcar no mínimo", _valMinSel = NumberEntry(v.MinSelected?.ToString(), "—")),
                    Field("Marcar no máximo", _valMaxSel = NumberEntry(v.MaxSelected?.ToString(), "—"))));
                break;
            case QuestionType.Date:
                ValidationFields.Children.Add(Pair(
                    Field("A partir de", _valMinDate = new Entry { Text = BrDate(v.MinDate), Placeholder = "dd/mm/aaaa", Keyboard = Keyboard.Numeric, TextColor = R("TextDark") }),
                    Field("Até", _valMaxDate = new Entry { Text = BrDate(v.MaxDate), Placeholder = "dd/mm/aaaa", Keyboard = Keyboard.Numeric, TextColor = R("TextDark") })));
                break;
        }
    }

    private Entry NumberEntry(string? text, string placeholder, bool decimals = false) => new()
    {
        Text = text,
        Placeholder = placeholder,
        Keyboard = Keyboard.Numeric,
        TextColor = R("TextDark")
    };

    private View Field(string caption, View input) => new VerticalStackLayout
    {
        Spacing = 0,
        Children = { new Label { Text = caption, Style = S("Muted"), FontSize = 12 }, input }
    };

    private static View Pair(View a, View b)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 12 };
        grid.Add(a, 0, 0);
        grid.Add(b, 1, 0);
        return grid;
    }

    private View SelectField(string text, Func<Task> onTap)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 10 };
        grid.Add(new Label { Text = text, Style = S("CardTitle"), FontSize = 14, VerticalOptions = LayoutOptions.Center }, 0, 0);
        grid.Add(new Path { Data = Icons.ChevronRight, Style = S("Chevron"), Rotation = 90 }, 1, 0);
        var field = new Border { Style = S("SelectField"), Content = grid };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await onTap();
        field.GestureRecognizers.Add(tap);
        return field;
    }

    private string FormatCaption() => _valFormat switch
    {
        QuestionValidation.FormatEmail => "Formato: e-mail",
        QuestionValidation.FormatPhone => "Formato: telefone",
        _ => "Formato: qualquer texto"
    };

    private async Task ChooseFormatAsync()
    {
        var key = await Sheets.ChooseAsync("Formato da resposta", new[]
        {
            new SheetOption("", "Qualquer texto", Icons.ShortText) { Selected = _valFormat is null },
            new SheetOption(QuestionValidation.FormatEmail, "E-mail", Icons.ShortText, "Ex.: nome@exemplo.com") { Selected = _valFormat == QuestionValidation.FormatEmail },
            new SheetOption(QuestionValidation.FormatPhone, "Telefone", Icons.ShortText, "Com DDD; teclado numérico") { Selected = _valFormat == QuestionValidation.FormatPhone },
        });
        if (key is null) return;
        ReadValidationFields();
        _valFormat = key.Length == 0 ? null : key;
        BuildValidationFields();
    }

    private string DecimalsCaption() => _valDecimals switch
    {
        null => "Casas decimais: livre",
        0 => "Casas decimais: só números inteiros",
        int n => $"Casas decimais: até {n}"
    };

    private async Task ChooseDecimalsAsync()
    {
        var key = await Sheets.ChooseAsync("Casas decimais", new[]
        {
            new SheetOption("", "Livre", Icons.Number) { Selected = _valDecimals is null },
            new SheetOption("0", "Só números inteiros", Icons.Number, "Ex.: idade, quantidade") { Selected = _valDecimals == 0 },
            new SheetOption("1", "Até 1 casa decimal", Icons.Number, "Ex.: 7,5") { Selected = _valDecimals == 1 },
            new SheetOption("2", "Até 2 casas decimais", Icons.Number, "Ex.: 7,25") { Selected = _valDecimals == 2 },
            new SheetOption("3", "Até 3 casas decimais", Icons.Number) { Selected = _valDecimals == 3 },
        });
        if (key is null) return;
        ReadValidationFields();
        _valDecimals = key.Length == 0 ? null : int.Parse(key);
        BuildValidationFields();
    }

    // ===================== Condição =====================

    private List<Question> Candidates => (_session?.PreviousQuestions ?? new()).Where(q => q.CanBeConditionSource).ToList();

    private void SetupCondition()
    {
        _condSource = string.IsNullOrEmpty(_q.DependsOnQuestionId) ? null : Candidates.FirstOrDefault(q => q.Id == _q.DependsOnQuestionId);
        _condNotEquals = _q.DependsOnEquals == null && _q.DependsOnNotEquals != null;
        _condValue = _q.DependsOnEquals ?? _q.DependsOnNotEquals;

        _conditionOn = _condSource != null;
        ConditionCard.IsVisible = _conditionOn;
        UpdateConditionFields();
    }

    private void OnRemoveConditionTapped(object? sender, TappedEventArgs e) => RemoveCondition();

    private void RemoveCondition()
    {
        _conditionOn = false;
        ConditionCard.IsVisible = false;
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private string QuestionCaption(Question q)
    {
        var numbers = _session?.Numbers ?? new();
        var prefix = numbers.TryGetValue(q.Id, out var n) ? $"{n}. " : "↳ ";
        return prefix + Shorten(string.IsNullOrWhiteSpace(q.Text) ? q.Id : q.Text, 140);
    }

    private async void OnConditionQuestionTapped(object? sender, TappedEventArgs e)
    {
        var options = Candidates.Select(q => new SheetOption(q.Id, QuestionCaption(q), QuestionTypeCatalog.IconFor(q.Type),
            $"{Question.TypeLabel(q.Type)}  ·  {q.Id}") { Selected = ReferenceEquals(q, _condSource) }).ToList();
        var key = await Sheets.ChooseAsync("Mostrar apenas se a pergunta…", options);
        if (key is null) return;
        var source = Candidates.First(q => q.Id == key);
        if (!ReferenceEquals(source, _condSource)) _condValue = null;
        _condSource = source;
        UpdateConditionFields();
    }

    private async void OnConditionOperatorTapped(object? sender, TappedEventArgs e)
    {
        bool multi = _condSource?.Type == QuestionType.MultiChoice;
        var key = await Sheets.ChooseAsync("Condição", new[]
        {
            new SheetOption("eq", multi ? "marcou" : "for igual a", Icons.Check, multi ? "Aparece quando a opção estiver marcada" : "Aparece só com esta resposta") { Selected = !_condNotEquals },
            new SheetOption("ne", multi ? "não marcou" : "for diferente de", Icons.Close, multi ? "Aparece quando a opção não estiver marcada" : "Aparece com qualquer outra resposta") { Selected = _condNotEquals },
        });
        if (key is null) return;
        _condNotEquals = key == "ne";
        UpdateConditionFields();
    }

    private async void OnConditionValueTapped(object? sender, TappedEventArgs e)
    {
        if (_condSource is null) return;
        var values = _condSource.ValueOptions();
        var key = values.Count >= Question.SearchThreshold
            ? await Sheets.PickAsync("Valor da resposta", values.Select(v => new SheetOption(v.Value, v.Label)).ToList(), _condValue,
                subtitle: QuestionCaption(_condSource))
            : await Sheets.ChooseAsync("Valor da resposta",
                values.Select(v => new SheetOption(v.Value, v.Label, null, $"código: {v.Value}") { Selected = v.Value == _condValue }),
                QuestionCaption(_condSource));
        if (key is null) return;
        _condValue = key;
        UpdateConditionFields();
    }

    private void UpdateConditionFields()
    {
        var source = _condSource;
        var values = source?.ValueOptions() ?? new();
        bool multi = source?.Type == QuestionType.MultiChoice;

        ConditionQuestionLabel.Text = source is null ? "Escolha uma pergunta anterior" : QuestionCaption(source);
        ConditionQuestionLabel.TextColor = source is null ? R("TextMuted") : R("TextDark");
        ConditionOperatorField.IsVisible = source != null;
        ConditionOperatorLabel.Text = multi ? (_condNotEquals ? "não marcou" : "marcou") : (_condNotEquals ? "for diferente de" : "for igual a");

        if (values.Count > 0)
        {
            var current = values.FirstOrDefault(v => v.Value == _condValue);
            ConditionValueField.IsVisible = true;
            ConditionValueLabel.Text = current?.Label ?? "Escolha o valor";
            ConditionValueLabel.TextColor = current is null ? R("TextMuted") : R("TextDark");
            ConditionValueEntry.IsVisible = false;
        }
        else
        {
            ConditionValueField.IsVisible = false;
            ConditionValueEntry.IsVisible = source != null;
            ConditionValueEntry.Text = _condValue ?? "";
            ConditionValueEntry.Keyboard = source?.Type == QuestionType.Number ? Keyboard.Numeric : Keyboard.Default;
            ConditionValueEntry.Placeholder = source?.Type switch
            {
                QuestionType.Date => "aaaa-mm-dd",
                QuestionType.Time => "hh:mm",
                _ => "Valor exato da resposta"
            };
        }
    }

    // ===================== Concluir =====================

    private async void OnCancelClicked(object? sender, EventArgs e) => await Shell.Current.GoToAsync("..");

    /// <summary>Limpa e confere uma lista de opções/linhas. Devolve os problemas encontrados.</summary>
    private IEnumerable<string> CleanItems(List<QuestionOption> list, HashSet<QuestionOption> newSet, string noun, string nounPlural)
    {
        list.RemoveAll(o => string.IsNullOrWhiteSpace(o.Label) && newSet.Contains(o));
        foreach (var o in list) o.Label = o.Label.Trim();
        if (list.Any(o => string.IsNullOrWhiteSpace(o.Label))) yield return $"Há {noun.ToLowerInvariant()} sem texto.";
        // Agrupa (rápido também em listas com milhares de itens).
        bool chained = ReferenceEquals(list, _q.Options) && _q.IsChainedList;
        var repeated = list.Where(o => o.Label.Length > 0)
            .GroupBy(o => (chained ? o.Parent ?? "" : "") + "\u0001" + NormalizeLabel(o.Label))
            .Where(g => g.Count() > 1).Select(g => g.First().Label).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ReferenceEquals(list, _q.Options) && _q.HasOther && list.Any(o => NormalizeLabel(o.Label) == NormalizeLabel(_q.EffectiveOtherLabel)))
            repeated.Add(_q.EffectiveOtherLabel);
        if (repeated.Count > 0) yield return $"{nounPlural} repetidas: " + string.Join(", ", repeated.Take(5).Select(r => $"\"{r}\"")) + (repeated.Count > 5 ? $" e mais {repeated.Count - 5}" : "") + ".";
        if (list.Select(o => o.Value).Distinct().Count() != list.Count) yield return $"Há {nounPlural.ToLowerInvariant()} com o mesmo código.";
    }

    private async void OnDoneClicked(object? sender, EventArgs e)
    {
        if (_session is null) return;

        _q.Text = (TextEditor.Text ?? "").Trim();
        _q.Note = _showDescription && !string.IsNullOrWhiteSpace(NoteEditor.Text) ? NoteEditor.Text.Trim() : null;
        _q.Required = RequiredSwitch.IsToggled;
        _q.Id = Slug.SanitizeCode(_q.Id);

        var problems = new List<string>();
        if (_q.Text.Length == 0) problems.Add("Escreva o texto da pergunta.");
        if (!FormValidator.IsValidCode(_q.Id)) problems.Add("Informe o código da variável (letras minúsculas, números e _).");
        else if (_session.OtherIds.Contains(_q.Id)) problems.Add($"O código \"{_q.Id}\" já é usado em outra pergunta.");

        if (_q.HasOptions)
        {
            string noun = _q.IsGrid ? "Coluna" : "Opção", plural = _q.IsGrid ? "Colunas" : "Opções";
            problems.AddRange(CleanItems(_q.Options, _newOptions, noun, plural));
            if (_q.ChoiceOptions().Count < 2) problems.Add(_q.IsGrid ? "Adicione pelo menos 2 colunas." : "Adicione pelo menos 2 opções.");
            if (_q.HasOther && _session.OtherIds.Contains(_q.OtherKey))
                problems.Add($"A coluna do \"Outro\" ({_q.OtherKey}) já é o código de outra pergunta.");
        }
        else
        {
            _q.Options.Clear();
        }

        if (_q.IsGrid)
        {
            problems.AddRange(CleanItems(_q.Rows!, _newRows, "Linha", "Linhas"));
            if (_q.Rows!.Count < 1) problems.Add("Adicione pelo menos 1 linha.");
        }
        else
        {
            _q.Rows = null;
        }

        if (!_q.SupportsOther)
        {
            _q.AllowOther = false;
        }
        if (!_q.AllowOther)
        {
            _q.OtherLabel = null;
            _q.OtherValue = null;
            _q.OtherCode = null;
        }

        if (_q.Type == QuestionType.Likert)
        {
            _q.LikertPoints = (int)PointsStepper.Value;
            _q.LikertMinLabel = string.IsNullOrWhiteSpace(MinLabelEntry.Text) ? Question.DefaultLikertMinLabel : MinLabelEntry.Text.Trim();
            _q.LikertMaxLabel = string.IsNullOrWhiteSpace(MaxLabelEntry.Text) ? Question.DefaultLikertMaxLabel : MaxLabelEntry.Text.Trim();
        }
        else
        {
            _q.LikertPoints = null;
            _q.LikertStart = null;
            _q.LikertMinLabel = null;
            _q.LikertMaxLabel = null;
        }

        if (_q.Type == QuestionType.Rating)
            _q.RatingMax = (int)RatingStepper.Value == Question.DefaultRatingMax ? null : (int)RatingStepper.Value;
        else
        {
            _q.RatingMax = null;
            _q.RatingIcon = null;
        }

        // Validação: só os campos que valem para o tipo.
        var rawProblems = new List<string>();
        if (_validationOn && SupportsValidation)
        {
            var v = new QuestionValidation();
            switch (_q.Type)
            {
                case QuestionType.Text:
                    v.TextFormat = _valFormat;
                    v.MaxLength = ReadPositiveInt(_valMaxLength, "Máximo de caracteres", rawProblems);
                    break;
                case QuestionType.Paragraph:
                    v.MaxLength = ReadPositiveInt(_valMaxLength, "Máximo de caracteres", rawProblems);
                    break;
                case QuestionType.Number:
                    v.Min = ReadNumber(_valMin, "Mínimo", rawProblems);
                    v.Max = ReadNumber(_valMax, "Máximo", rawProblems);
                    v.Decimals = _valDecimals;
                    _q.Unit = string.IsNullOrWhiteSpace(_valUnit?.Text) ? null : _valUnit!.Text.Trim();
                    if (v.Min is double a && v.Max is double b && a > b) rawProblems.Add("O mínimo é maior que o máximo.");
                    break;
                case QuestionType.MultiChoice:
                    v.MinSelected = ReadPositiveInt(_valMinSel, "Marcar no mínimo", rawProblems);
                    v.MaxSelected = ReadPositiveInt(_valMaxSel, "Marcar no máximo", rawProblems);
                    if (v.MinSelected is int c && v.MaxSelected is int d && c > d) rawProblems.Add("O mínimo de marcadas é maior que o máximo.");
                    if (v.MinSelected is int c2 && c2 > _q.ChoiceOptions().Count) rawProblems.Add("O mínimo de marcadas é maior que o número de opções.");
                    break;
                case QuestionType.Date:
                    v.MinDate = ReadDate(_valMinDate, "A partir de", rawProblems);
                    v.MaxDate = ReadDate(_valMaxDate, "Até", rawProblems);
                    if (Question.ParseIsoDate(v.MinDate) is DateTime e1 && Question.ParseIsoDate(v.MaxDate) is DateTime e2 && e1 > e2)
                        rawProblems.Add("A data mínima é depois da máxima.");
                    break;
            }
            _q.Validation = v.IsEmpty ? null : v;
        }
        else
        {
            _q.Validation = null;
        }
        if (_q.Type != QuestionType.Number) _q.Unit = null;
        CleanMediaSettings();
        problems.AddRange(CleanConsentSettings());
        problems.AddRange(CleanListSettings());
        problems.AddRange(rawProblems.Select(p => "Validação: " + p));

        // Condição
        _q.DependsOnQuestionId = null;
        _q.DependsOnEquals = null;
        _q.DependsOnNotEquals = null;
        if (_conditionOn)
        {
            var source = _condSource;
            string? value = null;
            if (source != null)
            {
                var values = source.ValueOptions();
                if (values.Count > 0)
                    value = values.Any(v => v.Value == _condValue) ? _condValue : null;
                else
                    value = string.IsNullOrWhiteSpace(ConditionValueEntry.Text) ? null : ConditionValueEntry.Text.Trim();
            }

            if (source is null || value is null)
                problems.Add("Complete a condição \"Mostrar apenas se\" (pergunta e valor) ou remova-a.");
            else
            {
                _q.DependsOnQuestionId = source.Id;
                if (_condNotEquals) _q.DependsOnNotEquals = value;
                else _q.DependsOnEquals = value;
            }
        }

        if (problems.Count > 0)
        {
            await Sheets.AlertAsync("Verifique a pergunta", "• " + string.Join("\n• ", problems), icon: Icons.Warning);
            return;
        }

        _session.Commit(_q);
        _session.Committed = true;
        await Shell.Current.GoToAsync("..");
    }

    private static int? ReadPositiveInt(Entry? entry, string caption, List<string> problems)
    {
        var text = entry?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (int.TryParse(text, out var n) && n > 0) return n;
        problems.Add($"\"{caption}\" deve ser um número inteiro maior que zero.");
        return null;
    }

    private static double? ReadNumber(Entry? entry, string caption, List<string> problems)
    {
        var text = entry?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (Question.TryParseNumber(text, out var n)) return n;
        problems.Add($"\"{caption}\" deve ser um número.");
        return null;
    }

    private static string? ReadDate(Entry? entry, string caption, List<string> problems)
    {
        var text = entry?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        var iso = ParseBrDate(text);
        if (iso is null) problems.Add($"\"{caption}\": use o formato dd/mm/aaaa.");
        return iso;
    }
}
