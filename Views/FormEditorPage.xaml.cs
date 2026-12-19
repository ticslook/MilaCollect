using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>
/// Editor de pesquisa: título, descrição, blocos e perguntas.
/// As alterações ficam numa cópia de trabalho, guardada automaticamente num rascunho do editor
/// (arquivo em AppDataDirectory/editor). "Salvar" grava a pesquisa e aplica a regra de versão.
/// </summary>
[QueryProperty(nameof(FormId), "formId")]
[QueryProperty(nameof(IsNew), "isNew")]
public partial class FormEditorPage : ContentPage
{
    private const int AutoSaveDelayMs = 800;

    private LocalForm? _local;
    private FormDefinition _baseline = new();
    private FormDefinition _work = new();
    private bool _initialized;
    private bool _dirty;
    private bool _leaving;
    private bool _loadingFields;
    private CancellationTokenSource? _autoSaveCts;

    public string FormId { get; set; } = "";
    public string IsNew { get; set; } = "";

    public FormEditorPage()
    {
        InitializeComponent();
        Body.SizeChanged += (_, _) => Layouts.CenterContent(Body, 16);
        Shell.SetBackButtonBehavior(this, new BackButtonBehavior
        {
            Command = new Command(async () => await ConfirmExitAsync())
        });
    }

    private string DraftPath => System.IO.Path.Combine(FileSystem.AppDataDirectory, "editor", $"{FormId}.json");

    private static Color R(string key) => (Color)Application.Current!.Resources[key];
    private static Style S(string key) => (Style)Application.Current!.Resources[key];

    // ===================== Ciclo de vida =====================

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_initialized)
        {
            // Voltando do editor de pergunta ou da pré-visualização.
            if (QuestionEditorSession.Current is { Committed: true })
            {
                QuestionEditorSession.Current = null;
                MarkDirty();
            }
            Render();
            return;
        }
        _initialized = true;

        await FormRepository.Instance.EnsureLoadedAsync();
        _local = FormRepository.Instance.Get(FormId);
        var def = FormRepository.Instance.GetDefinition(FormId);
        if (_local is null || def is null || !_local.IsEditable)
        {
            await Sheets.AlertAsync("Não é possível editar",
                "Esta pesquisa não pode ser editada neste aparelho. Use \"Duplicar para editar\" para criar uma cópia sua.");
            _leaving = true;
            await Shell.Current.GoToAsync("..");
            return;
        }

        _baseline = def.Clone();
        _work = def.Clone();
        if (_work.Blocks.Count == 0) _work.Blocks.Add(new FormBlock { Title = "Bloco 1" });

        await TryRecoverDraftAsync();

        _loadingFields = true;
        // Pesquisas antigas podem ter título maior que o limite: não corta, só pede para encurtar ao salvar.
        TitleEntry.MaxLength = Math.Max(FormValidator.MaxTitleLength, _work.Title?.Length ?? 0);
        TitleEntry.Text = _work.Title;
        UpdateTitleCounter();
        DescriptionEditor.Text = _work.Description;
        NumbersSwitch.IsToggled = _work.ShowNumbers;
        LocationSwitch.IsToggled = _work.RecordLocation;
        InterviewAudioSwitch.IsToggled = _work.RecordInterviewAudio;
        UpdateInterviewAudioField();
        _loadingFields = false;

        Render();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = ConfirmExitAsync();
        return true;
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_leaving && _dirty) await WriteDraftAsync();
    }

    // ===================== Rascunho do editor =====================

    private async Task TryRecoverDraftAsync()
    {
        try
        {
            if (!File.Exists(DraftPath)) return;
            var draft = FormJson.Deserialize<FormDefinition>(await File.ReadAllTextAsync(DraftPath));
            if (draft is null || FormJson.Serialize(draft) == FormJson.Serialize(_baseline))
            {
                DeleteDraft();
                return;
            }

            var recover = await Sheets.ConfirmAsync("Alterações não salvas",
                "Há alterações desta pesquisa que não foram salvas da última vez. Deseja recuperá-las?",
                "Recuperar", "Descartar", icon: Icons.Refresh);
            if (recover)
            {
                draft.Id = _baseline.Id;
                _work = draft;
                _dirty = true;
            }
            else
            {
                DeleteDraft();
            }
        }
        catch
        {
            DeleteDraft();
        }
    }

    private void MarkDirty()
    {
        _dirty = true;
        _autoSaveCts?.Cancel();
        var cts = _autoSaveCts = new CancellationTokenSource();
        _ = Task.Delay(AutoSaveDelayMs, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) MainThread.BeginInvokeOnMainThread(async () => await WriteDraftAsync());
        }, TaskScheduler.Default);
    }

    private async Task WriteDraftAsync()
    {
        if (!_dirty || _leaving) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DraftPath)!);
            await File.WriteAllTextAsync(DraftPath, FormJson.Serialize(_work));
        }
        catch
        {
            // Sem espaço ou sem acesso: o salvamento manual continua funcionando.
        }
    }

    private void DeleteDraft()
    {
        try { if (File.Exists(DraftPath)) File.Delete(DraftPath); } catch { }
    }

    // ===================== Campos gerais =====================

    private void OnTitleChanged(object? sender, TextChangedEventArgs e)
    {
        if (_loadingFields) return;
        _work.Title = e.NewTextValue ?? "";
        UpdateTitleCounter();
        MarkDirty();
    }

    private void UpdateTitleCounter()
    {
        var n = _work.Title?.Length ?? 0;
        TitleCounter.Text = $"{n}/{FormValidator.MaxTitleLength}";
        TitleCounter.TextColor = n > FormValidator.MaxTitleLength ? Color.FromArgb("#B3261E") : (Color)Application.Current!.Resources["TextMuted"];
    }

    private void OnDescriptionChanged(object? sender, TextChangedEventArgs e)
    {
        if (_loadingFields) return;
        _work.Description = e.NewTextValue ?? "";
        MarkDirty();
    }

    private void OnNumbersToggled(object? sender, ToggledEventArgs e)
    {
        if (_loadingFields) return;
        _work.ShowNumbers = e.Value;
        MarkDirty();
    }

    private void OnLocationToggled(object? sender, ToggledEventArgs e)
    {
        if (_loadingFields) return;
        _work.RecordLocation = e.Value;
        MarkDirty();
    }

    private async void OnInterviewAudioToggled(object? sender, ToggledEventArgs e)
    {
        UpdateInterviewAudioField();
        if (_loadingFields) return;
        _work.RecordInterviewAudio = e.Value;
        MarkDirty();
        if (e.Value)
            await Sheets.AlertAsync("Gravar a entrevista inteira",
                "No questionário aparece \"Gravar\" no topo. A gravação continua com a tela apagada (fica uma notificação) " +
                "e é salva junto com o rascunho.\n\n" + QuestionEditorPage.ConsentReminder, icon: Icons.Mic);
    }

    private void UpdateInterviewAudioField()
    {
        InterviewAudioMaxField.IsVisible = InterviewAudioSwitch.IsToggled;
        InterviewAudioMaxLabel.Text = $"Duração máxima: {_work.EffectiveInterviewAudioMaxMinutes} min";
    }

    private async void OnInterviewAudioMaxTapped(object? sender, TappedEventArgs e)
    {
        var key = await Sheets.ChooseAsync("Duração máxima da gravação",
            new[] { 30, 60, 90, 120, 180 }.Select(n => new SheetOption(n.ToString(), n < 60 ? $"{n} min" : n % 60 == 0 ? $"{n / 60} h" : $"{n / 60} h {n % 60} min", Icons.Mic)
            { Selected = n == _work.EffectiveInterviewAudioMaxMinutes }));
        if (key is null) return;
        var v = int.Parse(key);
        _work.InterviewAudioMaxMinutes = v == FormDefinition.DefaultInterviewAudioMaxMinutes ? null : v;
        UpdateInterviewAudioField();
        MarkDirty();
    }

    // ===================== Renderização =====================

    /// <summary>Blocos abertos no editor (por referência). Ao abrir, só o primeiro.</summary>
    private readonly HashSet<FormBlock> _expanded = new(ReferenceEqualityComparer.Instance);
    private Dictionary<Question, int> _problems = new(ReferenceEqualityComparer.Instance);

    private void Render()
    {
        var total = _work.AllQuestions().Count();
        InfoLabel.Text = $"Versão {_work.Version}  ·  {_work.Blocks.Count} bloco(s)  ·  {total} pergunta(s)";

        _expanded.RemoveWhere(b => !_work.Blocks.Contains(b));
        if (_expanded.Count == 0 && !_collapsedByUser && _work.Blocks.Count > 0) _expanded.Add(_work.Blocks[0]);

        _problems = new Dictionary<Question, int>(ReferenceEqualityComparer.Instance);
        FormValidator.Validate(_work, _problems);

        BlocksContainer.Children.Clear();
        _expandAllLabel = null; _expandAllIcon = null;
        if (_work.Blocks.Count > 1) BlocksContainer.Children.Add(BuildExpandAllRow());

        int number = 0;
        for (int b = 0; b < _work.Blocks.Count; b++)
            BlocksContainer.Children.Add(BuildBlock(b, ref number));
    }

    private bool _collapsedByUser;
    private Label? _expandAllLabel;
    private Microsoft.Maui.Controls.Shapes.Path? _expandAllIcon;

    private void UpdateExpandAllRow()
    {
        bool allOpen = _work.Blocks.All(_expanded.Contains);
        if (_expandAllLabel != null) _expandAllLabel.Text = allOpen ? "Recolher todos" : "Expandir todos";
        if (_expandAllIcon != null) _expandAllIcon.Rotation = allOpen ? -90 : 90;
    }

    private View BuildExpandAllRow()
    {
        bool allOpen = _work.Blocks.All(_expanded.Contains);
        var label = _expandAllLabel = new Label
        {
            Text = allOpen ? "Recolher todos" : "Expandir todos",
            TextColor = R("Green700"),
            FontFamily = "OpenSansSemibold",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center
        };
        var row = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Padding = new Thickness(4, 0, 4, 0)
        };
        row.Add(new Label { Text = "Blocos e perguntas", Style = S("SectionTitle"), FontSize = 16, VerticalOptions = LayoutOptions.Center }, 0, 0);
        var link = new HorizontalStackLayout
        {
            Spacing = 4,
            Padding = new Thickness(8, 8),
            Children =
            {
                (_expandAllIcon = new Microsoft.Maui.Controls.Shapes.Path
                {
                    Data = Icons.ChevronRight, Style = S("Icon"), WidthRequest = 16, HeightRequest = 16,
                    Rotation = allOpen ? -90 : 90
                }),
                label
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (_work.Blocks.All(_expanded.Contains)) { _expanded.Clear(); _collapsedByUser = true; }
            else foreach (var bl in _work.Blocks) _expanded.Add(bl);
            Render();
        };
        link.GestureRecognizers.Add(tap);
        row.Add(link, 1, 0);
        return row;
    }

    /// <summary>Bloco recolhível: cabeçalho com seta, "Bloco N de M", título, contador e menu; perguntas dentro.</summary>
    private View BuildBlock(int blockIndex, ref int number)
    {
        var block = _work.Blocks[blockIndex];
        bool open = _expanded.Contains(block);
        int problemCount = block.Questions.Sum(q => _problems.TryGetValue(q, out var n) ? n : 0);

        // ---- Cabeçalho ----
        var chevron = new Microsoft.Maui.Controls.Shapes.Path
        {
            Data = Icons.ChevronRight,
            Style = S("Icon"),
            WidthRequest = 22,
            HeightRequest = 22,
            Rotation = open ? 90 : 0,
            VerticalOptions = LayoutOptions.Center
        };

        var stack = new VerticalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        var top = new HorizontalStackLayout { Spacing = 6 };
        top.Children.Add(new Border
        {
            Style = S("Chip"),
            BackgroundColor = R("Green800"),
            Content = new Label { Text = $"Bloco {blockIndex + 1} de {_work.Blocks.Count}", Style = S("ChipLabel"), TextColor = R("White") }
        });
        var problemChip = new Border
        {
            Style = S("Chip"),
            BackgroundColor = R("DangerSoft"),
            IsVisible = problemCount > 0 && !open,
            Content = new Label
            {
                Text = problemCount == 1 ? "1 problema" : $"{problemCount} problemas",
                Style = S("ChipLabel"),
                TextColor = R("Danger")
            }
        };
        top.Children.Add(problemChip);
        stack.Children.Add(top);
        stack.Children.Add(new Label
        {
            Text = string.IsNullOrWhiteSpace(block.Title) ? $"Bloco {blockIndex + 1}" : block.Title,
            Style = S("SectionTitle")
        });
        int count = block.Questions.Count, required = block.Questions.Count(q => q.Required);
        stack.Children.Add(new Label
        {
            Text = (count == 1 ? "1 pergunta" : $"{count} perguntas") +
                   (count == 0 ? "" : required == 1 ? "  ·  1 obrigatória" : $"  ·  {required} obrigatórias"),
            Style = S("Muted"),
            FontSize = 12
        });

        var header = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        header.Add(chevron, 0, 0);
        header.Add(stack, 1, 0);
        header.Add(IconButton(Icons.MoreVert, async () => await BlockMenuAsync(blockIndex)), 2, 0);

        var headerCard = new Border
        {
            Style = S("Card"),
            Padding = new Thickness(12, 14, 6, 14),
            Content = header
        };

        // ---- Conteúdo ----
        var content = new VerticalStackLayout { Spacing = 10, IsVisible = open, Margin = new Thickness(10, 0, 0, 0) };
        if (block.Questions.Count == 0)
            content.Children.Add(new Label
            {
                Text = "Nenhuma pergunta neste bloco ainda.",
                Style = S("Muted"),
                Margin = new Thickness(8, 0)
            });
        for (int q = 0; q < block.Questions.Count; q++)
        {
            var question = block.Questions[q];
            if (!question.IsFollowUp) number++;
            content.Children.Add(BuildQuestionCard(blockIndex, q, question.IsFollowUp ? 0 : number));
        }
        content.Children.Add(BuildAddQuestionLink(blockIndex));

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            bool nowOpen = !content.IsVisible;
            if (nowOpen) _expanded.Add(block); else _expanded.Remove(block);
            if (!nowOpen && _expanded.Count == 0) _collapsedByUser = true;
            content.IsVisible = nowOpen;
            problemChip.IsVisible = problemCount > 0 && !nowOpen;
            UpdateExpandAllRow();
            await chevron.RotateTo(nowOpen ? 90 : 0, 160, Easing.CubicOut);
        };
        headerCard.GestureRecognizers.Add(tap);

        return new VerticalStackLayout
        {
            Spacing = 10,
            Margin = new Thickness(0, blockIndex == 0 ? 0 : 6, 0, 0),
            Children = { headerCard, content }
        };
    }
    /// <summary>Cartão-resumo da pergunta: nº, tipo com ícone, texto e selos.</summary>
    private View BuildQuestionCard(int blockIndex, int questionIndex, int number)
    {
        var q = _work.Blocks[blockIndex].Questions[questionIndex];

        var info = new VerticalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center };

        // Tipo com ícone
        info.Children.Add(new HorizontalStackLayout
        {
            Spacing = 6,
            Children =
            {
                new Microsoft.Maui.Controls.Shapes.Path
                {
                    Data = QuestionTypeCatalog.IconFor(q.Type),
                    Style = S("Icon"),
                    WidthRequest = 14,
                    HeightRequest = 14,
                    Fill = new SolidColorBrush(R("TextMuted"))
                },
                new Label { Text = Question.TypeLabel(q.Type), FontSize = 12, TextColor = R("TextMuted"), VerticalOptions = LayoutOptions.Center }
            }
        });

        info.Children.Add(new Label
        {
            Text = string.IsNullOrWhiteSpace(q.Text) ? "(sem texto)" : q.Text,
            Style = S("CardTitle"),
            FontSize = 15,
            MaxLines = 3,
            LineBreakMode = LineBreakMode.TailTruncation
        });

        var chips = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        void Chip(string text, Color? bg = null, Color? fg = null) => chips.Children.Add(new Border
        {
            Style = S("Chip"),
            BackgroundColor = bg ?? R("Green100"),
            Margin = new Thickness(0, 0, 6, 4),
            Content = new Label { Text = text, Style = S("ChipLabel"), TextColor = fg ?? R("Green800") }
        });
        if (q.Required) Chip("Obrigatória");
        if (q.IsGrid) Chip($"{q.GridRows().Count} linhas × {q.Options.Count} colunas", R("Surface"), R("TextMuted"));
        else if (q.HasOptions) Chip($"{q.ChoiceOptions().Count:N0} opções".Replace(",", "."), R("Surface"), R("TextMuted"));
        if (q.IsChainedList) Chip($"Lista de {q.ListParentId}", R("Surface"), R("TextMuted"));
        if (q.Validation is { IsEmpty: false }) Chip("Validação", R("Surface"), R("TextMuted"));
        if (q.HasOther) Chip($"com \"{q.EffectiveOtherLabel}\"", R("Surface"), R("TextMuted"));
        if (!string.IsNullOrEmpty(q.DependsOnQuestionId)) Chip($"Se {q.DependsOnQuestionId}", R("Surface"), R("TextMuted"));
        if (q.IsFollowUp) Chip("Subitem", R("Surface"), R("TextMuted"));
        if (_problems.TryGetValue(q, out var nProblems)) Chip(nProblems == 1 ? "Revisar" : $"Revisar ({nProblems})", R("DangerSoft"), R("Danger"));
        if (q.Type == QuestionType.Photo && q.EffectiveMaxPhotos > 1) Chip($"até {q.EffectiveMaxPhotos} fotos", R("Surface"), R("TextMuted"));
        if (q.Type == QuestionType.Location && q.DesiredAccuracyMeters is int acc) Chip($"precisão {acc} m", R("Surface"), R("TextMuted"));
        if (q.HasAnswerAudio) Chip("com áudio", R("Surface"), R("TextMuted"));
        Chip(q.Id, R("Surface"), R("Green700"));
        info.Children.Add(chips);

        var badge = new Border
        {
            BackgroundColor = R("Green100"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 15 },
            WidthRequest = 30,
            HeightRequest = 30,
            VerticalOptions = LayoutOptions.Start,
            Content = new Label
            {
                Text = number > 0 ? number.ToString() : "↳",
                FontSize = 12,
                FontFamily = "OpenSansSemibold",
                TextColor = R("Green800"),
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            }
        };

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 12
        };
        row.Add(badge, 0, 0);
        row.Add(info, 1, 0);
        row.Add(IconButton(Icons.MoreVert, async () => await QuestionMenuAsync(blockIndex, questionIndex)), 2, 0);

        var card = new Border
        {
            Style = S("Card"),
            Padding = new Thickness(14, 12, 4, 10),
            Margin = new Thickness(q.IsFollowUp ? 22 : 0, 0, 0, 0),
            Content = row
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await OpenQuestionEditorAsync(blockIndex, questionIndex);
        card.GestureRecognizers.Add(tap);
        return card;
    }

    private View BuildAddQuestionLink(int blockIndex)
    {
        var link = new HorizontalStackLayout
        {
            Spacing = 6,
            Padding = new Thickness(8, 4, 8, 4),
            Children =
            {
                new Microsoft.Maui.Controls.Shapes.Path { Data = Icons.Add, Style = S("Icon"), WidthRequest = 18, HeightRequest = 18 },
                new Label
                {
                    Text = "Pergunta neste bloco",
                    TextColor = R("Green700"),
                    FontFamily = "OpenSansSemibold",
                    FontSize = 14,
                    VerticalOptions = LayoutOptions.Center
                }
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await OpenQuestionEditorAsync(blockIndex, -1);
        link.GestureRecognizers.Add(tap);
        return link;
    }

    private Border IconButton(Geometry icon, Func<Task> action)
    {
        var border = new Border
        {
            Style = S("IconButton"),
            Content = new Microsoft.Maui.Controls.Shapes.Path
            {
                Data = icon,
                Style = S("Icon"),
                Fill = new SolidColorBrush(R("TextMuted"))
            }
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await action();
        border.GestureRecognizers.Add(tap);
        return border;
    }

    // ===================== Barra flutuante =====================

    private async void OnAddQuestionBarTapped(object? sender, TappedEventArgs e)
    {
        int blockIndex = _work.Blocks.Count - 1;
        // Bloco aberto mais abaixo; sem nenhum aberto, pergunta onde.
        var lastOpen = _work.Blocks.FindLastIndex(_expanded.Contains);
        if (lastOpen >= 0) blockIndex = lastOpen;
        else if (_work.Blocks.Count > 1)
        {
            var options = _work.Blocks.Select((b, i) => new SheetOption(i.ToString(),
                string.IsNullOrWhiteSpace(b.Title) ? $"Bloco {i + 1}" : b.Title, Icons.Blocks,
                $"Bloco {i + 1}  ·  {b.Questions.Count} pergunta(s)") { Selected = i == _work.Blocks.Count - 1 });
            var key = await Sheets.ChooseAsync("Adicionar pergunta em qual bloco?", options, "A pergunta entra no fim do bloco.");
            if (key is null) return;
            blockIndex = int.Parse(key);
        }
        await OpenQuestionEditorAsync(blockIndex, -1);
    }

    private void OnAddBlockBarTapped(object? sender, TappedEventArgs e) => OnAddBlockClicked(sender, e);

    private void OnPreviewBarTapped(object? sender, TappedEventArgs e) => OnPreviewClicked(sender, e);
    // ===================== Blocos =====================

    private async void OnAddBlockClicked(object? sender, EventArgs e)
    {
        var name = await Sheets.PromptAsync("Novo bloco", "Os blocos agrupam perguntas e aparecem como etapas na aplicação.",
            "Adicionar", $"Bloco {_work.Blocks.Count + 1}", "Nome do bloco");
        if (name is null) return;
        var nb = new FormBlock { Title = name.Trim() };
        _work.Blocks.Add(nb);
        _expanded.Add(nb);
        MarkDirty();
        Render();
    }

    private async Task RenameBlockAsync(int index)
    {
        var block = _work.Blocks[index];
        var name = await Sheets.PromptAsync("Renomear bloco", null, "Salvar", block.Title, "Nome do bloco");
        if (name is null) return;
        block.Title = name.Trim();
        MarkDirty();
        Render();
    }

    private async Task BlockMenuAsync(int index)
    {
        const string renomear = "renomear";
        const string subir = "subir";
        const string descer = "descer";
        const string duplicar = "duplicar";
        const string excluir = "excluir";

        var options = new List<SheetOption> { new(renomear, "Renomear", Icons.Edit) };
        if (index > 0) options.Add(new(subir, "Mover para cima", Icons.ArrowUp));
        if (index < _work.Blocks.Count - 1) options.Add(new(descer, "Mover para baixo", Icons.ArrowDown));
        options.Add(new(duplicar, "Duplicar bloco", Icons.Copy, "Cópia logo abaixo, com códigos novos"));
        options.Add(new(excluir, "Excluir bloco", Icons.Delete, "As perguntas do bloco também são excluídas") { Destructive = true });

        var choice = await Sheets.ChooseAsync(_work.Blocks[index].Title, options,
            $"Bloco {index + 1} de {_work.Blocks.Count}  ·  {_work.Blocks[index].Questions.Count} pergunta(s)");
        switch (choice)
        {
            case renomear:
                await RenameBlockAsync(index);
                return;
            case subir:
                Swap(_work.Blocks, index, index - 1);
                break;
            case descer:
                Swap(_work.Blocks, index, index + 1);
                break;
            case duplicar:
                var dup = DuplicateBlock(_work.Blocks[index]);
                _work.Blocks.Insert(index + 1, dup);
                _expanded.Add(dup);
                break;
            case excluir:
                var block = _work.Blocks[index];
                if (_work.Blocks.Count == 1)
                {
                    await Sheets.AlertAsync("Excluir bloco", "A pesquisa precisa de pelo menos um bloco.");
                    return;
                }
                if (block.Questions.Count > 0 && !await Sheets.ConfirmAsync("Excluir bloco",
                        $"O bloco \"{block.Title}\" tem {block.Questions.Count} pergunta(s), que também serão excluídas.",
                        "Excluir", destructive: true, icon: Icons.Delete))
                    return;
                _work.Blocks.RemoveAt(index);
                ClearBrokenConditions();
                break;
            default:
                return;
        }
        MarkDirty();
        Render();
    }

    // ===================== Perguntas =====================

    private async Task QuestionMenuAsync(int blockIndex, int questionIndex)
    {
        const string editar = "editar";
        const string subir = "subir";
        const string descer = "descer";
        const string duplicar = "duplicar";
        const string excluir = "excluir";

        var questions = _work.Blocks[blockIndex].Questions;
        var q = questions[questionIndex];
        bool canUp = questionIndex > 0 || blockIndex > 0;
        bool canDown = questionIndex < questions.Count - 1 || blockIndex < _work.Blocks.Count - 1;

        var options = new List<SheetOption> { new(editar, "Editar", Icons.Edit) };
        if (canUp) options.Add(new(subir, "Mover para cima", Icons.ArrowUp, questionIndex == 0 ? "Vai para o fim do bloco anterior" : null));
        if (canDown) options.Add(new(descer, "Mover para baixo", Icons.ArrowDown, questionIndex == questions.Count - 1 ? "Vai para o início do próximo bloco" : null));
        options.Add(new(duplicar, "Duplicar", Icons.Copy));
        options.Add(new(excluir, "Excluir pergunta", Icons.Delete) { Destructive = true });

        var title = string.IsNullOrWhiteSpace(q.Text) ? q.Id : q.Text;
        if (title.Length > 80) title = title[..80] + "…";

        var choice = await Sheets.ChooseAsync(title, options, $"{Question.TypeLabel(q.Type)}  ·  {q.Id}");
        switch (choice)
        {
            case editar:
                await OpenQuestionEditorAsync(blockIndex, questionIndex);
                return;

            case subir:
                if (questionIndex > 0)
                    Swap(questions, questionIndex, questionIndex - 1);
                else
                {
                    // Primeira do bloco: vai para o fim do bloco anterior.
                    questions.RemoveAt(questionIndex);
                    _work.Blocks[blockIndex - 1].Questions.Add(q);
                }
                break;

            case descer:
                if (questionIndex < questions.Count - 1)
                    Swap(questions, questionIndex, questionIndex + 1);
                else
                {
                    // Última do bloco: vai para o início do próximo bloco.
                    questions.RemoveAt(questionIndex);
                    _work.Blocks[blockIndex + 1].Questions.Insert(0, q);
                }
                break;

            case duplicar:
                var copy = FormJson.Clone(q);
                var ids = _work.AllQuestions().Select(x => x.Id).ToHashSet();
                copy.Id = Slug.Unique(Truncate(q.Id, 34) + "_copia", ids);
                questions.Insert(questionIndex + 1, copy);
                break;

            case excluir:
                var dependents = _work.AllQuestions().Where(x => x.DependsOnQuestionId == q.Id).ToList();
                var msg = dependents.Count == 0
                    ? "Excluir esta pergunta?"
                    : $"Excluir esta pergunta? {dependents.Count} pergunta(s) dependem dela e perderão a condição \"Mostrar apenas se\".";
                if (!await Sheets.ConfirmAsync("Excluir pergunta", msg, "Excluir", destructive: true, icon: Icons.Delete)) return;
                questions.RemoveAt(questionIndex);
                break;

            default:
                return;
        }

        // Mover pode deixar uma condição apontando para uma pergunta posterior.
        var broken = ClearBrokenConditions();
        MarkDirty();
        Render();
        if (broken > 0)
            await Sheets.AlertAsync("Condições removidas",
                $"{broken} pergunta(s) tinham a condição \"Mostrar apenas se\" ligada a uma pergunta que não vem mais antes delas. A condição foi removida.");
    }

    /// <summary>Cópia do bloco com códigos novos; condições internas passam a apontar para as cópias.</summary>
    private FormBlock DuplicateBlock(FormBlock source)
    {
        var copy = FormJson.Clone(source);
        copy.Title = (source.Title ?? "Bloco") + " (cópia)";
        var ids = _work.AllQuestions().Select(x => x.Id).ToHashSet();
        var map = new Dictionary<string, string>();
        foreach (var q in copy.Questions)
        {
            var newId = Slug.Unique(Truncate(q.Id, 34) + "_copia", ids);
            ids.Add(newId);
            map[q.Id] = newId;
            q.Id = newId;
            if (!string.IsNullOrEmpty(q.OtherCode)) q.OtherCode = null;
        }
        foreach (var q in copy.Questions)
        {
            if (q.DependsOnQuestionId != null && map.TryGetValue(q.DependsOnQuestionId, out var mapped))
                q.DependsOnQuestionId = mapped;
            if (q.ListParentId != null && map.TryGetValue(q.ListParentId, out var mappedParent))
                q.ListParentId = mappedParent;
        }
        return copy;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Remove condições que apontam para perguntas inexistentes ou posteriores. Devolve quantas.</summary>
    private int ClearBrokenConditions()
    {
        int count = 0;
        var earlier = new HashSet<string>();
        foreach (var q in _work.AllQuestions())
        {
            if (!string.IsNullOrEmpty(q.DependsOnQuestionId) && !earlier.Contains(q.DependsOnQuestionId))
            {
                q.DependsOnQuestionId = null;
                q.DependsOnEquals = null;
                q.DependsOnNotEquals = null;
                count++;
            }
            earlier.Add(q.Id);
        }
        return count;
    }

    private static void Swap<T>(List<T> list, int a, int b) => (list[a], list[b]) = (list[b], list[a]);

    private async Task OpenQuestionEditorAsync(int blockIndex, int questionIndex)
    {
        var block = _work.Blocks[blockIndex];
        _expanded.Add(block);
        var all = _work.AllQuestions().ToList();

        Question target;
        List<Question> previous;
        int number;
        if (questionIndex >= 0)
        {
            target = block.Questions[questionIndex];
            var pos = all.IndexOf(target);
            previous = all.Take(pos).ToList();
            number = previous.Count(x => !x.IsFollowUp) + 1;
        }
        else
        {
            target = new Question { Type = QuestionType.SingleChoice, Required = true };
            // Nova pergunta entra no fim do bloco: antes dela vêm os blocos anteriores e este bloco inteiro.
            previous = _work.Blocks.Take(blockIndex + 1).SelectMany(b => b.Questions).ToList();
            number = previous.Count(x => !x.IsFollowUp) + 1;
        }

        QuestionEditorSession.Current = new QuestionEditorSession
        {
            Working = FormJson.Clone(target),
            IsNew = questionIndex < 0,
            Number = number,
            PreviousQuestions = previous,
            OriginalHadOther = target.HasOther,
            Numbers = _work.QuestionNumbers(),
            OtherIds = all.Where(q => !ReferenceEquals(q, target)).Select(q => q.Id).ToHashSet(),
            Commit = edited =>
            {
                if (questionIndex >= 0)
                {
                    var oldId = block.Questions[questionIndex].Id;
                    block.Questions[questionIndex] = edited;
                    // Código mudou: atualiza as condições que usavam o código antigo.
                    if (oldId != edited.Id)
                    {
                        foreach (var q in _work.AllQuestions().Where(q => q.DependsOnQuestionId == oldId))
                            q.DependsOnQuestionId = edited.Id;
                        foreach (var q in _work.AllQuestions().Where(q => q.ListParentId == oldId))
                            q.ListParentId = edited.Id;
                    }
                }
                else
                {
                    block.Questions.Add(edited);
                }
                // Perguntas criadas junto (ex.: "Município" da lista pronta do IBGE) entram logo depois.
                var at = block.Questions.IndexOf(edited) + 1;
                foreach (var extra in QuestionEditorSession.Current?.Extra ?? new())
                    block.Questions.Insert(at++, extra);
            }
        };

        await Shell.Current.GoToAsync(nameof(QuestionEditorPage));
    }

    // ===================== Pré-visualizar e salvar =====================

    private async void OnPreviewClicked(object? sender, EventArgs e)
    {
        var problems = FormValidator.Validate(_work);
        if (!_work.AllQuestions().Any())
        {
            await Sheets.AlertAsync("Pré-visualizar", "Adicione pelo menos uma pergunta para testar.");
            return;
        }
        if (problems.Count > 0 && !await Sheets.ConfirmAsync("Pesquisa incompleta", ProblemsText(problems), "Testar assim", "Corrigir", icon: Icons.Warning))
            return;

        FormRepository.Instance.PreviewDefinition = _work.Clone();
        await Shell.Current.GoToAsync($"{nameof(FormRunnerPage)}?formId={FormRepository.PreviewId}");
    }

    private static string ProblemsText(List<string> problems) =>
        "• " + string.Join("\n• ", problems.Take(8)) + (problems.Count > 8 ? $"\n• ... e mais {problems.Count - 8}" : "");

    private async void OnSaveClicked(object? sender, EventArgs e) => await SaveAsync();

    /// <summary>Grava a pesquisa. Devolve false se o usuário desistiu.</summary>
    private async Task<bool> SaveAsync()
    {
        if (_local is null) return false;

        if (FormValidator.TitleProblem(_work.Title) is { } titulo)
        {
            await Sheets.AlertAsync("Título da pesquisa", titulo, icon: Icons.Warning);
            TitleEntry.Focus();
            return false;
        }
        for (int i = 0; i < _work.Blocks.Count; i++)
            if (string.IsNullOrWhiteSpace(_work.Blocks[i].Title)) _work.Blocks[i].Title = $"Bloco {i + 1}";

        var problems = FormValidator.Validate(_work);
        if (problems.Count > 0 && !await Sheets.ConfirmAsync("Pesquisa ainda não está pronta",
                ProblemsText(problems) + "\n\nVocê pode salvar e terminar depois, mas ela só poderá ser aplicada quando estiver completa.",
                "Salvar assim", "Continuar editando", icon: Icons.Warning))
            return false;

        // Regra de versão: com respostas desta versão, mudança de estrutura cria nova versão.
        var responses = await DatabaseService.Instance.GetResponsesForFormAsync(_local.Id);
        var sameVersion = responses.Count(r => r.EffectiveFormVersion == _baseline.Version);
        if (sameVersion > 0)
        {
            var changes = FormValidator.StructuralChanges(_baseline, _work);
            if (changes.Count > 0)
            {
                var ok = await Sheets.ConfirmAsync("Nova versão do questionário",
                    $"Esta pesquisa já tem {sameVersion} resposta(s) na versão {_baseline.Version}. Estas mudanças alteram a estrutura dos dados:\n\n• " +
                    string.Join("\n• ", changes.Take(6)) + (changes.Count > 6 ? "\n• ..." : "") +
                    $"\n\nA pesquisa passará para a versão {_baseline.Version + 1}. As respostas já coletadas continuam salvas e indicam a versão usada.",
                    $"Salvar versão {_baseline.Version + 1}", icon: Icons.Warning);
                if (!ok) return false;
                _work.Version = _baseline.Version + 1;
            }
        }

        _autoSaveCts?.Cancel();
        await FormRepository.Instance.SaveAsync(_local, _work.Clone());
        _baseline = _work.Clone();
        _dirty = false;
        DeleteDraft();
        Render();

        await Sheets.AlertAsync("Pesquisa salva",
            problems.Count == 0 ? "A pesquisa está pronta para aplicar." : "Rascunho salvo. Complete as perguntas antes de aplicar.");
        return true;
    }

    private async Task ConfirmExitAsync()
    {
        if (_leaving) return;

        if (_dirty)
        {
            const string salvar = "salvar";
            const string descartar = "descartar";
            var choice = await Sheets.ChooseAsync("Sair do editor?", new[]
            {
                new SheetOption(salvar, "Salvar e sair", Icons.Save, "Grava as alterações na pesquisa"),
                new SheetOption(descartar, "Descartar alterações", Icons.Undo, "Volta para a última versão salva") { Destructive = true },
            }, "Há alterações que ainda não foram salvas.");
            if (choice == salvar)
            {
                if (!await SaveAsync()) return;
            }
            else if (choice != descartar)
            {
                return;
            }
        }

        _leaving = true;
        _autoSaveCts?.Cancel();
        DeleteDraft();

        // Pesquisa criada agora e deixada sem nenhuma pergunta: não fica na lista.
        if (IsNew == "1" && _local != null && !_baseline.AllQuestions().Any())
            await FormRepository.Instance.DeleteAsync(_local.Id);

        await Shell.Current.GoToAsync("..");
    }
}

/// <summary>Pergunta em edição, compartilhada entre o FormEditorPage e o QuestionEditorPage.</summary>
public class QuestionEditorSession
{
    public static QuestionEditorSession? Current { get; set; }

    public required Question Working { get; init; }
    public bool IsNew { get; init; }
    public int Number { get; init; }
    public List<Question> PreviousQuestions { get; init; } = new();
    public Dictionary<string, int> Numbers { get; init; } = new();
    public bool OriginalHadOther { get; init; }
    public HashSet<string> OtherIds { get; init; } = new();
    public required Action<Question> Commit { get; init; }

    /// <summary>Perguntas a inserir logo depois desta ao concluir (ex.: lista pronta Estado → Município).</summary>
    public List<Question> Extra { get; } = new();
    public bool Committed { get; set; }
}
