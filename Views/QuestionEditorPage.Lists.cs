using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;
using Path = Microsoft.Maui.Controls.Shapes.Path;

namespace MilaCollect.Views;

/// <summary>
/// Lista suspensa no editor: lista encadeada ("Depende de outra lista"), colar opções, importar de CSV/XLSX,
/// lista pronta de estados e municípios (IBGE) e resumo das listas grandes (milhares de itens).
/// </summary>
public partial class QuestionEditorPage
{
    /// <summary>A partir de quantas opções o editor mostra um resumo em vez de um campo por opção.</summary>
    private const int LargeListThreshold = 40;

    private bool IsLargeList => _q.Type == QuestionType.Dropdown && _q.Options.Count > LargeListThreshold;

    private Question? ListParent => _q.IsChainedList
        ? (_session?.PreviousQuestions ?? new()).FirstOrDefault(q => q.Id == _q.ListParentId)
        : null;

    private static string Count(int n) => n.ToString("N0", new System.Globalization.CultureInfo("pt-BR"));

    // ===================== Painel abaixo das opções =====================

    private void RenderListTools()
    {
        if (ListToolsPanel is null) return;
        ListToolsPanel.Children.Clear();
        ListToolsPanel.IsVisible = _q.Type == QuestionType.Dropdown;
        if (!ListToolsPanel.IsVisible) return;

        if (_q.IsChainedList)
        {
            var parent = ListParent;
            ListToolsPanel.Children.Add(InfoRow(Icons.Link,
                parent is null
                    ? $"Depende de \"{_q.ListParentId}\", que não vem antes desta pergunta."
                    : $"Depende de: {QuestionCaption(parent)}. Na aplicação, só aparecem os itens da opção escolhida nela.",
                parent is null ? R("Danger") : R("TextMuted"), ChooseListParentAsync));
        }

        var pills = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        pills.Children.Add(Pill(Icons.Paste, "Colar opções", PasteOptionsAsync));
        pills.Children.Add(Pill(Icons.Upload, "Importar CSV/XLSX", ImportOptionsAsync));
        pills.Children.Add(Pill(Icons.LocationOn, "Estados e municípios", UseIbgeListAsync));
        if (!_q.IsChainedList) pills.Children.Add(Pill(Icons.Link, "Depende de outra lista", ChooseListParentAsync));
        ListToolsPanel.Children.Add(pills);

        var searchNote = _q.Options.Count >= Question.SearchThreshold
            ? "Na aplicação, a lista abre com o campo \"Pesquisar\" (ignora acentos e maiúsculas)."
            : $"Com {Question.SearchThreshold} opções ou mais, a lista ganha o campo \"Pesquisar\".";
        ListToolsPanel.Children.Add(new Label { Text = searchNote, Style = S("Muted"), FontSize = 12 });

        foreach (var extra in _session?.Extra ?? new())
            ListToolsPanel.Children.Add(InfoRow(Icons.Add,
                $"Ao concluir, a pergunta \"{extra.Text}\" ({Count(extra.Options.Count)} opções, código {extra.Id}) entra logo depois desta.",
                R("Green700"), null));
    }

    private View InfoRow(Geometry icon, string text, Color color, Func<Task>? onTap)
    {
        var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 8 };
        grid.Add(new Path { Data = icon, Style = S("Icon"), WidthRequest = 16, HeightRequest = 16, Fill = new SolidColorBrush(color), VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 2, 0, 0) }, 0, 0);
        grid.Add(new Label { Text = text, FontSize = 13, TextColor = color }, 1, 0);
        if (onTap != null)
        {
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await onTap();
            grid.GestureRecognizers.Add(tap);
        }
        return grid;
    }

    private View Pill(Geometry icon, string text, Func<Task> onTap)
    {
        var row = new HorizontalStackLayout { Spacing = 6 };
        row.Children.Add(new Path { Data = icon, Style = S("Icon"), WidthRequest = 16, HeightRequest = 16, VerticalOptions = LayoutOptions.Center });
        row.Children.Add(new Label { Text = text, FontSize = 13, TextColor = R("Green800"), FontFamily = "OpenSansSemibold", VerticalOptions = LayoutOptions.Center });
        var border = new Border
        {
            BackgroundColor = R("Green100"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Content = row
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await onTap();
        border.GestureRecognizers.Add(tap);
        return border;
    }

    // ===================== Linhas de opção =====================

    private void SetCodeLabel(Label code, List<QuestionOption> list, QuestionOption opt, string noun)
    {
        bool dup = IsDuplicateLabel(list, opt);
        string text = dup ? $"{noun} repetida: use um texto diferente" : $"código: {opt.Value}";
        bool missingParent = false;
        if (ReferenceEquals(list, _q.Options) && _q.IsChainedList)
        {
            var parentLabel = ListParent?.Options.FirstOrDefault(o => o.Value == opt.Parent)?.Label;
            missingParent = parentLabel is null;
            text += missingParent ? "  ·  toque para escolher a lista mãe" : $"  ·  de: {parentLabel}";
        }
        code.Text = text;
        code.TextColor = dup || missingParent ? R("Danger") : R("TextMuted");
    }

    private async Task<bool> ChooseOptionParentAsync(QuestionOption opt)
    {
        var parent = ListParent;
        if (parent is null) return false;
        var key = await Sheets.PickAsync($"\"{(opt.Label.Length > 0 ? opt.Label : "Opção")}\" pertence a…",
            parent.Options.Select(o => new SheetOption(o.Value, o.Label)).ToList(), opt.Parent, subtitle: QuestionCaption(parent));
        if (string.IsNullOrEmpty(key)) return false;
        opt.Parent = key;
        return true;
    }

    // ===================== Lista grande: resumo =====================

    private View BuildLargeListSummary()
    {
        var stack = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(0, 4, 0, 4) };
        var meta = $"{Count(_q.Options.Count)} opções";
        if (_q.IsChainedList) meta += $" em {Count(_q.Options.Select(o => o.Parent).Distinct().Count())} itens da lista mãe";
        stack.Children.Add(new Label { Text = meta, Style = S("CardTitle") });
        var sample = string.Join(", ", _q.Options.Take(4).Select(o => o.Label)) + "…";
        stack.Children.Add(new Label { Text = sample, Style = S("Muted"), FontSize = 13, LineBreakMode = LineBreakMode.TailTruncation });

        var buttons = new Grid { ColumnDefinitions = { new(GridLength.Star), new(GridLength.Star) }, ColumnSpacing = 10 };
        var view = new Button { Text = "Ver e pesquisar", Style = S("SoftButton") };
        view.Clicked += async (_, _) => await BrowseLargeListAsync();
        var clear = new Button { Text = "Limpar lista", Style = S("SoftButton"), TextColor = R("Danger") };
        clear.Clicked += async (_, _) => await ClearListAsync();
        buttons.Add(view, 0, 0);
        buttons.Add(clear, 1, 0);
        stack.Children.Add(buttons);
        return stack;
    }

    private async Task BrowseLargeListAsync()
    {
        var parentLabels = ListParent?.Options.ToDictionary(o => o.Value, o => o.Label);
        string Title(QuestionOption o) => parentLabels != null && o.Parent != null && parentLabels.TryGetValue(o.Parent, out var p)
            ? $"{o.Label}  ·  {p}" : o.Label;

        var key = await Sheets.PickAsync("Opções da lista", _q.Options.Select(o => new SheetOption(o.Value, Title(o))).ToList(),
            subtitle: "Toque numa opção para editar ou excluir.");
        if (string.IsNullOrEmpty(key)) return;
        var opt = _q.Options.FirstOrDefault(o => o.Value == key);
        if (opt is null) return;

        var actions = new List<SheetOption>
        {
            new("editar", "Editar texto", Icons.Edit, $"código: {opt.Value}"),
        };
        if (_q.IsChainedList) actions.Add(new("mae", "Mudar lista mãe", Icons.Link, null));
        actions.Add(new("excluir", "Excluir opção", Icons.Delete, null) { Destructive = true });

        switch (await Sheets.ChooseAsync(opt.Label, actions))
        {
            case "editar":
                var text = await Sheets.PromptAsync("Editar opção", null, "Salvar", opt.Label, "Texto da opção", 120);
                if (string.IsNullOrWhiteSpace(text)) return;
                opt.Label = text.Trim();
                if (_newOptions.Contains(opt)) opt.Value = MakeCode(_q.Options, opt, "op");
                break;
            case "mae":
                await ChooseOptionParentAsync(opt);
                break;
            case "excluir":
                if (!_newOptions.Contains(opt) && !_session!.IsNew &&
                    !await Sheets.ConfirmAsync("Excluir opção",
                        $"Excluir \"{opt.Label}\"? Se a pesquisa já tiver respostas, isso cria uma nova versão do questionário.",
                        "Excluir", destructive: true, icon: Icons.Delete))
                    return;
                _q.Options.Remove(opt);
                break;
            default:
                return;
        }
        RenderOptions();
    }

    private async Task ClearListAsync()
    {
        if (!await Sheets.ConfirmAsync("Limpar lista",
                $"Remover as {Count(_q.Options.Count)} opções desta lista?" +
                (_session!.IsNew ? "" : " Se a pesquisa já tiver respostas, isso cria uma nova versão do questionário."),
                "Limpar", destructive: true, icon: Icons.Delete))
            return;
        _q.Options.Clear();
        _newOptions.Clear();
        EnsureFirstOption();
        RenderOptions();
    }

    private async Task AddOptionByPromptAsync()
    {
        var text = await Sheets.PromptAsync("Nova opção", null, "Adicionar", null, "Texto da opção", 120);
        if (string.IsNullOrWhiteSpace(text)) return;
        var opt = new QuestionOption { Label = text.Trim() };
        _q.Options.Add(opt);
        _newOptions.Add(opt);
        opt.Value = MakeCode(_q.Options, opt, "op");
        if (_q.IsChainedList && !await ChooseOptionParentAsync(opt))
            opt.Parent = null; // o aviso de "sem lista mãe" aparece na validação
        RenderOptions();
    }

    // ===================== Depende de outra lista =====================

    private async Task ChooseListParentAsync()
    {
        var candidates = (_session?.PreviousQuestions ?? new()).Where(q => q.Type == QuestionType.Dropdown).ToList();
        if (candidates.Count == 0 && !_q.IsChainedList)
        {
            await Sheets.AlertAsync("Nenhuma lista anterior",
                "Crie antes, nesta pesquisa, a lista suspensa de que esta depende (ex.: \"Estado\" antes de \"Município\"). " +
                "Ou use a lista pronta \"Estados e municípios\".", icon: Icons.Link);
            return;
        }

        var options = candidates.Select(q => new SheetOption(q.Id, QuestionCaption(q), Icons.Link,
            $"{Count(q.Options.Count)} opções  ·  {q.Id}") { Selected = q.Id == _q.ListParentId }).ToList();
        if (_q.IsChainedList)
            options.Add(new SheetOption("", "Não depende de outra lista", Icons.Close, "Mostra todas as opções") { Group = " " });

        var key = await Sheets.ChooseAsync("Esta lista depende de…", options,
            "Na aplicação, só aparecem os itens da opção escolhida na lista mãe. Ao mudar a resposta dela, esta é apagada.");
        if (key is null) return;
        if (key.Length == 0)
        {
            _q.ListParentId = null;
            foreach (var o in _q.Options) o.Parent = null;
        }
        else
        {
            _q.ListParentId = key;
            var parent = candidates.First(q => q.Id == key);
            var valid = parent.Options.Select(o => o.Value).ToHashSet();
            int missing = _q.Options.Count(o => o.Parent is null || !valid.Contains(o.Parent));
            if (missing > 0 && _q.Options.Any(o => o.Label.Length > 0))
                await Sheets.AlertAsync("Indique a lista mãe de cada opção",
                    $"{Count(missing)} opção(ões) ainda não dizem a que item de \"{Shorten(parent.Text, 60)}\" pertencem. " +
                    "Toque no código abaixo de cada opção, ou use \"Colar opções\" no formato mãe;item.", icon: Icons.Link);
        }
        RenderOptions();
    }

    // ===================== Colar e importar =====================

    private async Task PasteOptionsAsync()
    {
        var parent = ListParent;
        var example = parent is null
            ? "Uma opção por linha. Ex.:\nCacau\nCafé\nBanana"
            : $"Uma opção por linha, no formato mãe;item (também aceita tabulação, como ao copiar do Excel). A mãe é o texto ou o código de uma opção de \"{Shorten(parent.Text, 50)}\". Ex.:\n{parent.Options.FirstOrDefault()?.Label ?? "Lista mãe"};Primeiro item\n{parent.Options.FirstOrDefault()?.Label ?? "Lista mãe"};Segundo item";
        var text = await Sheets.PromptMultilineAsync("Colar opções", example, "Adicionar",
            parent is null ? "Cole aqui" : "mãe;item");
        if (string.IsNullOrWhiteSpace(text)) return;
        await AddLinesAsync(ListSources.ParseText(text, parent != null), "colado");
    }

    private async Task ImportOptionsAsync()
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Escolha a planilha ou o CSV com as opções" });
            if (file is null) return;
            var ext = System.IO.Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext is not (".csv" or ".txt" or ".xlsx" or ".xlsm"))
            {
                await Sheets.AlertAsync("Arquivo não suportado", "Use um arquivo .csv, .txt ou .xlsx.");
                return;
            }
            var lines = await ListSources.ReadFileAsync(file, ListParent != null);
            await AddLinesAsync(lines, file.FileName);
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível ler o arquivo", ex.Message);
        }
    }

    private async Task AddLinesAsync(List<ListLine> lines, string source)
    {
        if (lines.Count == 0)
        {
            await Sheets.AlertAsync("Nada para adicionar", "Não encontrei opções no texto.");
            return;
        }

        // Só a "Opção 1" vazia criada automaticamente? Substitui sem perguntar.
        var real = _q.Options.Where(o => !string.IsNullOrWhiteSpace(o.Label)).ToList();
        bool replace = false;
        if (real.Count > 0)
        {
            var choice = await Sheets.ChooseAsync($"{Count(lines.Count)} opções encontradas", new[]
            {
                new SheetOption("add", "Adicionar ao fim", Icons.Add, $"Mantém as {Count(real.Count)} opções atuais"),
                new SheetOption("replace", "Substituir a lista", Icons.Undo,
                    _session!.IsNew ? "Remove as opções atuais" : "Remove as opções atuais (com respostas, cria nova versão)") { Destructive = true },
            });
            if (choice is null) return;
            replace = choice == "replace";
        }
        if (ListParent != null)
        {
            try { await ListSources.LoadIbgeAsync(); } catch { /* só serve para aceitar siglas de UF */ }
        }
        _q.Options.RemoveAll(o => string.IsNullOrWhiteSpace(o.Label));
        if (replace)
        {
            _q.Options.Clear();
            _newOptions.Clear();
        }

        var (added, unknown, repeated) = ListSources.ToOptions(lines, _q.Options, ListParent);
        _q.Options.AddRange(added);
        foreach (var o in added) _newOptions.Add(o);
        EnsureFirstOption();
        RenderOptions();

        var msg = $"{Count(added.Count)} opção(ões) adicionada(s).";
        if (repeated > 0) msg += $"\n{Count(repeated)} repetida(s) ignorada(s).";
        if (unknown > 0) msg += $"\n{Count(unknown)} linha(s) ignorada(s): a mãe não existe em \"{ListParent?.Id}\" (ou faltou o \";\").";
        await Sheets.AlertAsync("Opções adicionadas", msg, icon: Icons.Check);
    }

    // ===================== Lista pronta: IBGE =====================

    private async Task UseIbgeListAsync()
    {
        if (!await Sheets.ConfirmAsync("Estados e municípios do Brasil",
                "Esta pergunta vira \"Estado (UF)\", com as 27 UFs, e ao concluir entra logo depois a pergunta \"Município\", " +
                "com os 5.571 municípios, que depende dela (só mostra os do estado escolhido).\n\n" +
                "Os códigos são os do IBGE (UF com 2 dígitos, município com 7). Exportando com \"códigos\", a planilha traz o código do IBGE. " +
                "Fonte: IBGE, API de localidades.",
                "Usar a lista", icon: Icons.LocationOn))
            return;

        List<ListSources.Uf> ufs;
        List<ListSources.Municipio> municipios;
        try
        {
            (ufs, municipios) = await ListSources.LoadIbgeAsync();
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Lista indisponível", ex.Message);
            return;
        }

        if (string.IsNullOrWhiteSpace(TextEditor.Text) || TextEditor.Text.Trim().Length < 3)
            TextEditor.Text = "Estado (UF)";
        if (_autoId && _session != null)
        {
            _q.Id = Slug.Unique($"q{(_q.IsFollowUp ? Math.Max(1, _session.Number - 1) : _session.Number)}_uf", _session.OtherIds);
            _autoId = false;
            RenderChips();
        }
        _q.Type = QuestionType.Dropdown;
        _q.ListParentId = null;
        _q.AllowOther = false;
        _q.Options = ufs.Select(u => new QuestionOption { Value = u.Code, Label = u.Name }).ToList();
        _newOptions.Clear(); // códigos fixos (IBGE): não acompanham o texto

        var used = new HashSet<string>(_session?.OtherIds ?? new HashSet<string>()) { _q.Id };
        var municipio = new Question
        {
            Id = Slug.Unique($"q{(_session?.Number ?? 1) + 1}_municipio", used),
            Text = "Município",
            Type = QuestionType.Dropdown,
            Required = RequiredSwitch.IsToggled,
            ListParentId = _q.Id,
            Options = municipios.Select(m => new QuestionOption { Value = m.Code, Label = m.Name, Parent = m.UfCode }).ToList()
        };
        _session?.Extra.Clear();
        _session?.Extra.Add(municipio);

        UpdateTypeField();
        UpdateTypeSections();
        RenderOptions();
        BuildValidationFields();
    }

    /// <summary>Concluir: limpa as configurações de lista encadeada de quem não é lista suspensa.</summary>
    private IEnumerable<string> CleanListSettings()
    {
        if (_q.Type != QuestionType.Dropdown)
        {
            _q.ListParentId = null;
            foreach (var o in _q.Options) o.Parent = null;
            _session?.Extra.Clear();
            yield break;
        }
        if (!_q.IsChainedList)
            foreach (var o in _q.Options) o.Parent = null;
        else
        {
            var parent = ListParent;
            if (parent is null) yield return "A lista mãe precisa ser uma lista suspensa anterior a esta pergunta.";
            else
            {
                var valid = parent.Options.Select(o => o.Value).ToHashSet();
                var missing = _q.Options.Count(o => o.Parent is null || !valid.Contains(o.Parent));
                if (missing > 0) yield return $"{Count(missing)} opção(ões) sem item da lista mãe.";
            }
        }
        // O "Município" da lista pronta segue o código final do "Estado".
        foreach (var extra in _session?.Extra ?? new()) extra.ListParentId = _q.Id;
    }
}
