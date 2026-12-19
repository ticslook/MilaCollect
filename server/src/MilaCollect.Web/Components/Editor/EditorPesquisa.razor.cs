using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using MilaCollect.Api;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Models;
using MilaCollect.Services;
using MilaCollect.Shared;
using MilaCollect.Web.Publico;

namespace MilaCollect.Web.Components.Editor;

/// <summary>
/// Editor de pesquisas do site (Blazor interativo no servidor), no estilo do editor do app: blocos, perguntas de
/// todos os tipos, opções (colar, CSV, IBGE, lista encadeada), validações, condições e termo. Salva rascunho sozinho
/// e publica versões pelo FormEditorService (mesmas regras do app: FormValidator).
/// </summary>
public partial class EditorPesquisa : ComponentBase, IAsyncDisposable
{
    [Parameter] public Guid Id { get; set; }

    [Inject] private IServiceScopeFactory Scopes { get; set; } = default!;
    [Inject] private AuthenticationStateProvider Auth { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private IJSRuntime Js { get; set; } = default!;
    [Inject] private ILogger<EditorPesquisa> Log { get; set; } = default!;

    /// <summary>Listas com mais itens que isto aparecem resumidas, com busca (como no app).</summary>
    private const int BigList = 60;
    private const int AutosaveMs = 2500;

    private FormDefinition? def;
    private EditorState? meta;
    private string? loadError;
    private Guid userId;

    private Question? active;
    private readonly HashSet<FormBlock> collapsed = new();
    private readonly HashSet<Question> autoId = new();
    private readonly HashSet<QuestionOption> autoValue = new();
    private readonly Dictionary<Question, string> listSearch = new();
    private readonly Dictionary<Question, string> pasteText = new();
    private readonly HashSet<Question> pasteOpen = new();

    private bool dirty;
    private bool saving;
    private DateTime? savedAt;
    private string? saveError;
    private Timer? timer;

    // Publicar
    private bool publishOpen;
    private List<string> problems = new();
    private List<string> changes = new();
    private bool publishing;
    private int titleMax = MilaCollect.Services.FormValidator.MaxTitleLength;
    private string? publishMessage;
    private string? publishError;

    private int PublishedVersion => meta?.PublishedVersion ?? 0;
    private int NextVersion => PublishedVersion + 1;

    protected override async Task OnInitializedAsync()
    {
        // Pré-renderização (resposta HTML imediata): só o esqueleto. Os dados vêm quando a conexão interativa abre,
        // sem consultar o banco duas vezes.
        if (!RendererInfo.IsInteractive) return;
        var state = await Auth.GetAuthenticationStateAsync();
        if (state.User.UserId() is not Guid uid)
        {
            Nav.NavigateTo($"/entrar?ReturnUrl={Uri.EscapeDataString($"/pesquisas/{Id}/editar")}", forceLoad: true);
            return;
        }
        userId = uid;
        try
        {
            await using var scope = Scopes.CreateAsyncScope();
            var editor = scope.ServiceProvider.GetRequiredService<FormEditorService>();
            meta = await editor.OpenAsync(Id, userId);
            def = meta.Definition;
            savedAt = meta.DraftUpdatedAt;
            // Título antigo maior que o limite não é cortado: o campo aceita o tamanho atual e o Publicar pede para encurtar.
            titleMax = Math.Max(MilaCollect.Services.FormValidator.MaxTitleLength, def.Title?.Length ?? 0);
            if (def.AllQuestions().FirstOrDefault() is null) AddQuestion(def.Blocks[0], null, markDirty: false);
        }
        catch (FormException ex)
        {
            loadError = ex.Message;
        }
    }

    // ===================== Rascunho =====================

    private void Changed()
    {
        dirty = true;
        saveError = null;
        timer ??= new Timer(_ => InvokeAsync(AutosaveAsync));
        timer.Change(AutosaveMs, Timeout.Infinite);
        _ = Js.InvokeVoidAsync("mcEditor.setDirty", true);
    }

    private async Task AutosaveAsync()
    {
        if (!dirty || saving) return;
        await SaveAsync();
        StateHasChanged();
    }

    private async Task<bool> SaveAsync()
    {
        if (def is null) return false;
        saving = true;
        try
        {
            dirty = false;
            Clean(def);
            await using var scope = Scopes.CreateAsyncScope();
            var editor = scope.ServiceProvider.GetRequiredService<FormEditorService>();
            savedAt = await editor.SaveDraftAsync(Id, userId, def.Clone());
            if (meta is not null) meta = meta with { HasDraft = true, DraftUpdatedAt = savedAt };
            saveError = null;
            if (!dirty) _ = Js.InvokeVoidAsync("mcEditor.setDirty", false);
            return true;
        }
        catch (Exception ex)
        {
            dirty = true;
            saveError = ex is FormException fe ? fe.Message : "Não foi possível salvar agora. Verifique a conexão; o editor tenta de novo.";
            if (ex is not FormException) Log.LogWarning(ex, "Falha ao salvar o rascunho do editor");
            timer?.Change(AutosaveMs * 4, Timeout.Infinite);
            return false;
        }
        finally
        {
            saving = false;
        }
    }

    private async Task SaveNowAsync()
    {
        timer?.Change(Timeout.Infinite, Timeout.Infinite);
        await SaveAsync();
    }

    private async Task DiscardDraftAsync()
    {
        if (!await Js.InvokeAsync<bool>("confirm",
                $"Descartar o rascunho e voltar para a versão publicada ({PublishedVersion})? As mudanças não publicadas serão perdidas."))
            return;
        try
        {
            timer?.Change(Timeout.Infinite, Timeout.Infinite);
            await using var scope = Scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<FormEditorService>().DiscardDraftAsync(Id, userId);
            dirty = false;
            await Js.InvokeVoidAsync("mcEditor.setDirty", false);
            Nav.NavigateTo($"/pesquisas/{Id}/editar", forceLoad: true);
        }
        catch (FormException ex)
        {
            saveError = ex.Message;
        }
    }

    private async Task DownloadAsync()
    {
        if (dirty && !await SaveAsync()) return;
        await Js.InvokeVoidAsync("mcEditor.setDirty", false);
        Nav.NavigateTo($"/pesquisas/{Id}/questionario?rascunho=1", forceLoad: true);
    }

    // ===================== Publicar =====================

    private async Task OpenPublishAsync()
    {
        if (def is null) return;
        publishMessage = null;
        publishError = null;
        Clean(def);
        problems = FormEditorService.Problems(def);
        changes = new();
        if (problems.Count == 0)
        {
            await using var scope = Scopes.CreateAsyncScope();
            var published = await scope.ServiceProvider.GetRequiredService<FormEditorService>().PublishedAsync(Id);
            changes = FormEditorService.Changes(published, def);
        }
        publishOpen = true;
    }

    private async Task PublishAsync()
    {
        if (def is null) return;
        publishing = true;
        publishError = null;
        try
        {
            timer?.Change(Timeout.Infinite, Timeout.Infinite);
            Clean(def);
            await using var scope = Scopes.CreateAsyncScope();
            var me = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.FindAsync(userId)
                     ?? throw new FormException("sem_login", "Sua sessão terminou. Entre de novo.");
            var result = await scope.ServiceProvider.GetRequiredService<FormEditorService>().PublishAsync(Id, me, def.Clone());
            dirty = false;
            savedAt = null;
            def.Version = result.Version;
            meta = meta! with { PublishedVersion = result.Version, Published = true, HasDraft = false, DraftUpdatedAt = null };
            await Js.InvokeVoidAsync("mcEditor.setDirty", false);
            publishMessage = result.NewVersion && result.Version == 1
                ? $"A pesquisa está publicada (versão 1). Para baixar no app, use o código {meta.Code}; quem você convidar para a equipe vê a pesquisa na lista."
                : result.NewVersion
                ? $"Versão {result.Version} publicada. Quem já tem a pesquisa no app recebe a atualização ao baixar de novo; para baixar pela primeira vez, use o código {meta.Code}."
                : $"Nada mudou em relação à versão {result.Version} publicada.";
        }
        catch (FormException ex)
        {
            publishError = ex.Message;
        }
        finally
        {
            publishing = false;
        }
    }

    private void ClosePublish()
    {
        publishOpen = false;
        publishMessage = null;
        publishError = null;
    }

    private void GoTo(Question q)
    {
        publishOpen = false;
        active = q;
        foreach (var b in def!.Blocks.Where(b => b.Questions.Contains(q))) collapsed.Remove(b);
    }

    // ===================== Blocos =====================

    private void AddBlock()
    {
        var block = new FormBlock { Title = $"Bloco {def!.Blocks.Count + 1}" };
        def.Blocks.Add(block);
        AddQuestion(block, null);
    }

    private async Task DeleteBlockAsync(FormBlock block)
    {
        if (def!.Blocks.Count <= 1)
        {
            await Js.InvokeVoidAsync("alert", "A pesquisa precisa de pelo menos um bloco.");
            return;
        }
        if (block.Questions.Count > 0 && !await Js.InvokeAsync<bool>("confirm",
                $"Excluir o bloco \"{block.Title}\" e as {block.Questions.Count} pergunta(s) dele?"))
            return;
        def.Blocks.Remove(block);
        if (active is not null && block.Questions.Contains(active)) active = null;
        Changed();
    }

    private void MoveBlock(FormBlock block, int delta)
    {
        var i = def!.Blocks.IndexOf(block);
        var j = i + delta;
        if (j < 0 || j >= def.Blocks.Count) return;
        def.Blocks.RemoveAt(i);
        def.Blocks.Insert(j, block);
        Changed();
    }

    private void ToggleBlock(FormBlock block)
    {
        if (!collapsed.Remove(block)) collapsed.Add(block);
    }

    private void ToggleAllBlocks()
    {
        if (collapsed.Count == def!.Blocks.Count) collapsed.Clear();
        else foreach (var b in def.Blocks) collapsed.Add(b);
    }

    // ===================== Perguntas =====================

    private void AddQuestion(FormBlock block, Question? after, bool markDirty = true)
    {
        var q = new Question { Type = QuestionType.SingleChoice, Options = new() };
        var index = after is null ? block.Questions.Count : block.Questions.IndexOf(after) + 1;
        block.Questions.Insert(index, q);
        autoId.Add(q);
        q.Id = SuggestId(q);
        AddOption(q, q.Options, markDirty: false);
        AddOption(q, q.Options, markDirty: false);
        active = q;
        collapsed.Remove(block);
        if (markDirty) Changed();
    }

    private void Duplicate(FormBlock block, Question q)
    {
        var copy = FormJson.Clone(q);
        copy.Text = string.IsNullOrWhiteSpace(q.Text) ? "" : q.Text + " (cópia)";
        copy.Id = Slug.Unique(q.Id, OtherIds(null)); // q3_idade → q3_idade_2
        if (copy.HasOther) copy.OtherCode = null;
        block.Questions.Insert(block.Questions.IndexOf(q) + 1, copy);
        active = copy;
        Changed();
    }

    private async Task DeleteQuestionAsync(FormBlock block, Question q)
    {
        var dependents = def!.AllQuestions().Where(x => x.DependsOnQuestionId == q.Id || x.ListParentId == q.Id).ToList();
        var msg = $"Excluir a pergunta {(string.IsNullOrWhiteSpace(q.Text) ? q.Id : $"\"{Short(q.Text, 60)}\"")}?";
        if (dependents.Count > 0)
            msg += $"\n\n{dependents.Count} pergunta(s) dependem dela (condição ou lista encadeada) e ficarão sem essa ligação.";
        if (!await Js.InvokeAsync<bool>("confirm", msg)) return;
        block.Questions.Remove(q);
        foreach (var d in dependents)
        {
            if (d.DependsOnQuestionId == q.Id) { d.DependsOnQuestionId = null; d.DependsOnEquals = null; d.DependsOnNotEquals = null; }
            if (d.ListParentId == q.Id) { d.ListParentId = null; foreach (var o in d.Options) o.Parent = null; }
        }
        if (active == q) active = null;
        Changed();
    }

    /// <summary>Sobe/desce; no topo/fim do bloco passa para o bloco vizinho.</summary>
    private void MoveQuestion(FormBlock block, Question q, int delta)
    {
        var i = block.Questions.IndexOf(q);
        var j = i + delta;
        var bi = def!.Blocks.IndexOf(block);
        if (j >= 0 && j < block.Questions.Count)
        {
            block.Questions.RemoveAt(i);
            block.Questions.Insert(j, q);
        }
        else if (delta < 0 && bi > 0)
        {
            block.Questions.RemoveAt(i);
            def.Blocks[bi - 1].Questions.Add(q);
            collapsed.Remove(def.Blocks[bi - 1]);
        }
        else if (delta > 0 && bi < def.Blocks.Count - 1)
        {
            block.Questions.RemoveAt(i);
            def.Blocks[bi + 1].Questions.Insert(0, q);
            collapsed.Remove(def.Blocks[bi + 1]);
        }
        else return;
        Changed();
    }

    private void Activate(Question q) => active = active == q ? null : q;

    private void TextChanged(Question q)
    {
        if (autoId.Contains(q)) q.Id = SuggestId(q);
        Changed();
    }

    private void IdChanged(Question q)
    {
        autoId.Remove(q);
        q.Id = Slug.SanitizeCode(q.Id);
        Changed();
    }

    private void FollowUpChanged(Question q)
    {
        if (autoId.Contains(q)) q.Id = SuggestId(q);
        Changed();
    }

    private async Task ChangeTypeAsync(Question q, string? value)
    {
        if (!Enum.TryParse<QuestionType>(value, out var type) || type == q.Type) return;
        var old = q.Type;
        q.Type = type;
        if (q.HasOptions && q.Options.Count == 0) { AddOption(q, q.Options, false); AddOption(q, q.Options, false); }
        if (q.IsGrid)
        {
            q.Rows ??= new();
            if (q.Rows.Count == 0) { AddOption(q, q.Rows, false); AddOption(q, q.Rows, false); }
            if (!(old is QuestionType.ChoiceGrid or QuestionType.CheckboxGrid) && q.Options.Count < 2)
                while (q.Options.Count < 2) AddOption(q, q.Options, false);
        }
        if (type == QuestionType.Consent)
        {
            if (string.IsNullOrWhiteSpace(q.Text)) q.Text = "Termo de Consentimento Livre e Esclarecido (TCLE)";
            q.Required = true;
            if (autoId.Contains(q)) q.Id = SuggestId(q);
        }
        if (type == QuestionType.Audio)
            await Js.InvokeVoidAsync("alert",
                "Pergunta de áudio: a gravação só acontece no app. Lembre de informar no termo de consentimento que haverá gravação de voz.");
        if (!q.SupportsOther) q.AllowOther = false;
        if (type != QuestionType.Dropdown) { q.ListParentId = null; foreach (var o in q.Options) o.Parent = null; }
        if (q.IsCapture) q.RecordAudio = false;
        Changed();
    }

    // ===================== Opções (e linhas de grade) =====================

    private void AddOption(Question q, List<QuestionOption> list, bool markDirty = true)
    {
        var label = list == q.Rows ? $"Linha {list.Count + 1}" : $"Opção {list.Count + 1}";
        var o = new QuestionOption { Label = label };
        o.Value = UniqueValue(list, Slug.Make(label, 30), o);
        list.Add(o);
        autoValue.Add(o);
        if (markDirty) Changed();
    }

    private void OptionLabelChanged(List<QuestionOption> list, QuestionOption o)
    {
        if (autoValue.Contains(o)) o.Value = UniqueValue(list, Slug.Make(o.Label, 30), o);
        Changed();
    }

    private void OptionValueChanged(QuestionOption o)
    {
        autoValue.Remove(o);
        o.Value = Slug.SanitizeCode(o.Value);
        Changed();
    }

    private void RemoveOption(List<QuestionOption> list, QuestionOption o)
    {
        list.Remove(o);
        Changed();
    }

    private void MoveOption(List<QuestionOption> list, QuestionOption o, int delta)
    {
        var i = list.IndexOf(o);
        var j = i + delta;
        if (j < 0 || j >= list.Count) return;
        list.RemoveAt(i);
        list.Insert(j, o);
        Changed();
    }

    private static string UniqueValue(List<QuestionOption> list, string baseCode, QuestionOption? self)
    {
        if (string.IsNullOrEmpty(baseCode)) baseCode = $"op{list.Count + 1}";
        var used = list.Where(x => x != self).Select(x => x.Value).ToHashSet();
        return Slug.Unique(baseCode, used);
    }

    private void TogglePaste(Question q)
    {
        if (!pasteOpen.Remove(q)) pasteOpen.Add(q);
    }

    /// <summary>Colar: uma opção por linha; encadeada "mãe;item" (ou tabulação). Substitui ou acrescenta.</summary>
    private async Task ApplyPasteAsync(Question q, bool replace)
    {
        var text = pasteText.GetValueOrDefault(q) ?? "";
        var (added, unmatched) = AddLines(q, text.Split('\n'), replace);
        if (added == 0)
        {
            await Js.InvokeVoidAsync("alert", "Nenhuma opção encontrada. Escreva uma por linha.");
            return;
        }
        pasteText[q] = "";
        pasteOpen.Remove(q);
        if (unmatched > 0)
            await Js.InvokeVoidAsync("alert", $"{unmatched} linha(s) não encontraram o item na lista mãe e ficaram sem ligação.");
        Changed();
    }

    private async Task ImportFileAsync(Question q, InputFileChangeEventArgs e)
    {
        try
        {
            using var reader = new StreamReader(e.File.OpenReadStream(5 * 1024 * 1024), detectEncodingFromByteOrderMarks: true);
            var text = await reader.ReadToEndAsync();
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            // CSV com ";" ou ",": usa as duas primeiras colunas (mãe;item na encadeada, ou rótulo;código).
            var (added, unmatched) = AddLines(q, lines, replace: true, csv: true);
            await Js.InvokeVoidAsync("alert", added == 0
                ? "O arquivo não tem linhas com texto."
                : $"{added} opção(ões) importada(s)." + (unmatched > 0 ? $" {unmatched} sem item na lista mãe." : ""));
            if (added > 0) Changed();
        }
        catch (IOException)
        {
            await Js.InvokeVoidAsync("alert", "Arquivo grande demais (máximo 5 MB) ou ilegível. Use CSV ou texto (uma opção por linha).");
        }
    }

    private (int Added, int Unmatched) AddLines(Question q, IEnumerable<string> lines, bool replace, bool csv = false)
    {
        var parent = ListParent(q);
        var list = replace ? new List<QuestionOption>() : q.Options.ToList();
        int added = 0, unmatched = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim().Trim('\uFEFF');
            if (line.Length == 0) continue;
            string label = line;
            string? parentKey = null, code = null;
            var parts = line.Split(line.Contains('\t') ? '\t' : ';');
            if (csv && parts.Length == 1 && line.Contains(',')) parts = line.Split(',');
            parts = parts.Select(p => p.Trim().Trim('"')).ToArray();
            if (parent is not null && parts.Length >= 2) { parentKey = parts[0]; label = parts[1]; }
            else if (csv && parts.Length >= 2) { label = parts[0]; code = Slug.SanitizeCode(parts[1]); }
            else if (parts.Length >= 1 && csv) label = parts[0];
            if (label.Length == 0) continue;
            if (added == 0 && csv && Slug.Fold(label) is "rotulo" or "opcao" or "label" or "item" or "municipio") continue; // cabeçalho

            var o = new QuestionOption { Label = label };
            o.Value = UniqueValue(list, string.IsNullOrEmpty(code) ? Slug.Make(label, 30) : code, o);
            if (parent is not null)
            {
                o.Parent = MatchParent(parent, parentKey);
                if (o.Parent is null) unmatched++;
            }
            list.Add(o);
            autoValue.Add(o);
            added++;
        }
        if (added > 0) q.Options = list;
        return (added, unmatched);
    }

    private static string? MatchParent(Question parent, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var k = key.Trim();
        var byValue = parent.Options.FirstOrDefault(p => p.Value == k);
        if (byValue is not null) return byValue.Value;
        var fold = Slug.Fold(k);
        var byLabel = parent.Options.FirstOrDefault(p => Slug.Fold(p.Label) == fold);
        if (byLabel is not null) return byLabel.Value;
        // Lista mãe com as UFs do IBGE: aceita a sigla (RO;Porto Velho).
        var uf = Ibge.Ufs.FirstOrDefault(u => string.Equals(u.Sigla, k, StringComparison.OrdinalIgnoreCase));
        return uf is not null && parent.Options.Any(p => p.Value == uf.Code) ? uf.Code : null;
    }

    /// <summary>Lista pronta: a pergunta vira "Estado (UF)" e entra logo depois "Município", encadeada (códigos do IBGE).</summary>
    private async Task UseIbgeAsync(FormBlock block, Question q)
    {
        if (!await Js.InvokeAsync<bool>("confirm",
                "Esta pergunta vira \"Estado (UF)\", com as 27 UFs, e entra logo depois a pergunta \"Município\", com os 5.571 " +
                "municípios, que depende dela (só mostra os do estado escolhido).\n\nOs códigos são os do IBGE (UF com 2 dígitos, " +
                "município com 7). Fonte: IBGE, API de localidades."))
            return;
        if (string.IsNullOrWhiteSpace(q.Text) || q.Text.Trim().Length < 3) q.Text = "Estado (UF)";
        if (autoId.Contains(q))
        {
            q.Id = Slug.Unique($"q{Number(q)}_uf", OtherIds(q));
            autoId.Remove(q);
        }
        q.Type = QuestionType.Dropdown;
        q.ListParentId = null;
        q.AllowOther = false;
        q.Options = Ibge.Ufs.Select(u => new QuestionOption { Value = u.Code, Label = u.Name }).ToList();
        var used = OtherIds(null);
        var municipio = new Question
        {
            Id = Slug.Unique($"q{Number(q) + 1}_municipio", used),
            Text = "Município",
            Type = QuestionType.Dropdown,
            Required = q.Required,
            ListParentId = q.Id,
            Options = Ibge.Municipios.Select(m => new QuestionOption { Value = m.Code, Label = m.Name, Parent = m.UfCode }).ToList()
        };
        block.Questions.Insert(block.Questions.IndexOf(q) + 1, municipio);
        Changed();
    }

    // ===================== Condição e lista mãe =====================

    private List<Question> EarlierQuestions(Question q) => def!.AllQuestions().TakeWhile(x => x != q).ToList();

    private Question? Find(string? id) => string.IsNullOrEmpty(id) ? null : def!.AllQuestions().FirstOrDefault(x => x.Id == id);

    private Question? ListParent(Question q) => q.IsChainedList ? Find(q.ListParentId) : null;

    private void SetCondition(Question q, string? sourceId)
    {
        q.DependsOnQuestionId = string.IsNullOrEmpty(sourceId) ? null : sourceId;
        q.DependsOnEquals = null;
        q.DependsOnNotEquals = null;
        if (Find(q.DependsOnQuestionId) is { } src && src.ValueOptions() is { Count: > 0 } opts) q.DependsOnEquals = opts[0].Value;
        else if (q.DependsOnQuestionId is not null) q.DependsOnEquals = "";
        Changed();
    }

    private string ConditionOperator(Question q) => q.DependsOnNotEquals is not null ? "diferente" : "igual";

    private string? ConditionValue(Question q) => q.DependsOnNotEquals ?? q.DependsOnEquals;

    private void SetConditionOperator(Question q, string? op)
    {
        var value = ConditionValue(q) ?? "";
        if (op == "diferente") { q.DependsOnNotEquals = value; q.DependsOnEquals = null; }
        else { q.DependsOnEquals = value; q.DependsOnNotEquals = null; }
        Changed();
    }

    private void SetConditionValue(Question q, string? value)
    {
        if (q.DependsOnNotEquals is not null) q.DependsOnNotEquals = value ?? "";
        else q.DependsOnEquals = value ?? "";
        Changed();
    }

    private void SetListParent(Question q, string? parentId)
    {
        q.ListParentId = string.IsNullOrEmpty(parentId) ? null : parentId;
        foreach (var o in q.Options) o.Parent = null;
        Changed();
    }

    // ===================== Códigos e números =====================

    private int Number(Question q)
    {
        var all = def!.AllQuestions().ToList();
        var i = all.IndexOf(q);
        return i < 0 ? all.Count + 1 : i + 1;
    }

    private HashSet<string> OtherIds(Question? except)
    {
        var set = new HashSet<string>();
        foreach (var x in def!.AllQuestions())
        {
            if (x == except) continue;
            if (!string.IsNullOrEmpty(x.Id)) set.Add(x.Id);
            if (x.HasOther) set.Add(x.OtherKey);
        }
        return set;
    }

    /// <summary>q{n}_palavras (subitem usa o número da pergunta anterior), único na pesquisa: igual ao app.</summary>
    private string SuggestId(Question q)
    {
        var n = Number(q);
        if (q.IsFollowUp) n = Math.Max(1, n - 1);
        var slug = Slug.Make(q.Text, 20, '_', 3);
        return Slug.Unique($"q{n}" + (slug.Length > 0 ? "_" + slug : ""), OtherIds(q));
    }

    private string Numbering(Question q, Dictionary<string, int> numbers) =>
        def!.ShowNumbers && numbers.TryGetValue(q.Id, out var n) ? $"{n}." : "";

    // ===================== Validação (campos opcionais) =====================

    private QuestionValidation V(Question q) => q.Validation ??= new QuestionValidation();

    private void SetDate(Question q, bool min, object? value)
    {
        var v = string.IsNullOrWhiteSpace(value?.ToString()) ? null : value!.ToString();
        if (min) V(q).MinDate = v; else V(q).MaxDate = v;
        Changed();
    }

    private void SetLikertStart(Question q, object? value)
    {
        q.LikertStart = value?.ToString() == "0" ? 0 : 1;
        Changed();
    }

    /// <summary>Antes de salvar/publicar: tira configurações que não valem para o tipo e validações vazias.</summary>
    private static void Clean(FormDefinition def)
    {
        foreach (var q in def.AllQuestions())
        {
            if (q.Validation is { IsEmpty: true }) q.Validation = null;
            if (!q.IsGrid) q.Rows = null;
            if (!q.HasOptions) q.Options = new();
            if (q.Type != QuestionType.Dropdown) q.ListParentId = null;
            if (!q.IsChainedList) foreach (var o in q.Options) o.Parent = null;
            if (!q.SupportsOther) { q.AllowOther = false; q.OtherLabel = null; q.OtherValue = null; q.OtherCode = null; }
            if (q.Type != QuestionType.Consent) { q.ConsentText = null; q.RequireFullRead = false; q.ConsentRefusal = null; }
            if (q.Type != QuestionType.Likert) { q.LikertPoints = null; q.LikertStart = null; q.LikertMinLabel = null; q.LikertMaxLabel = null; }
            if (q.Type != QuestionType.Rating) { q.RatingMax = null; q.RatingIcon = null; }
            if (q.Type != QuestionType.Number) q.Unit = null;
            if (q.Type != QuestionType.Photo) { q.MaxPhotos = null; q.AllowGallery = false; }
            if (q.Type != QuestionType.Location) q.DesiredAccuracyMeters = null;
            if (q.Type != QuestionType.Audio) q.MaxAudioMinutes = null;
            if (q.IsCapture) q.RecordAudio = false;
            if (string.IsNullOrWhiteSpace(q.Note)) q.Note = null;
            if (string.IsNullOrEmpty(q.DependsOnQuestionId)) { q.DependsOnQuestionId = null; q.DependsOnEquals = null; q.DependsOnNotEquals = null; }
        }
        if (!def.RecordInterviewAudio) def.InterviewAudioMaxMinutes = null;
    }

    // ===================== Texto =====================

    private static string Short(string? s, int max)
    {
        s = (s ?? "").ReplaceLineEndings(" ").Trim();
        return s.Length > max ? s[..(max - 1)] + "…" : s;
    }

    private string SavedLabel =>
        saving ? "Salvando…"
        : saveError is not null ? saveError
        : dirty ? "Alterações não salvas"
        : savedAt is DateTime d ? $"Rascunho salvo às {ResponseService.ToLocal(d):HH:mm}"
        : meta?.Published == true ? $"Igual à versão {PublishedVersion} publicada"
        : "Ainda não publicada";

    public static readonly (string Group, QuestionType Type, string Description)[] Types =
    [
        ("Texto", QuestionType.Text, "Uma linha: nome, e-mail, telefone…"),
        ("Texto", QuestionType.Paragraph, "Resposta longa"),
        ("Consentimento", QuestionType.Consent, "Termo com \"Li e concordo\""),
        ("Escolha", QuestionType.SingleChoice, "Uma opção entre várias"),
        ("Escolha", QuestionType.MultiChoice, "Marcar uma ou mais"),
        ("Escolha", QuestionType.Dropdown, "Uma opção numa lista (com busca)"),
        ("Escolha", QuestionType.YesNo, "Sim e Não"),
        ("Escala", QuestionType.Likert, "Pontos com rótulos nas pontas"),
        ("Escala", QuestionType.Rating, "Estrelas, corações ou joinhas"),
        ("Grade", QuestionType.ChoiceGrid, "Linhas com uma opção cada"),
        ("Grade", QuestionType.CheckboxGrid, "Linhas com uma ou mais opções"),
        ("Data e hora", QuestionType.Date, "Dia, mês e ano"),
        ("Data e hora", QuestionType.Time, "Hora e minuto"),
        ("Campo", QuestionType.Number, "Número, com unidade e limites"),
        ("Mídia e localização (só no app)", QuestionType.Photo, "Foto pela câmera"),
        ("Mídia e localização (só no app)", QuestionType.Location, "Coordenadas GPS"),
        ("Mídia e localização (só no app)", QuestionType.Audio, "Gravação de voz"),
    ];

    public async ValueTask DisposeAsync()
    {
        if (timer is not null) await timer.DisposeAsync();
        // Fechou a aba com algo pendente: grava o que der (o circuito ainda está vivo por alguns instantes).
        if (dirty && def is not null && !saving)
        {
            try { await SaveAsync(); } catch { /* sem conexão com o banco: o aviso de saída já alertou */ }
        }
    }
}
