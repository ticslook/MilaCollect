using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Models;
using MilaCollect.Services;
using MilaCollect.Shared;

namespace MilaCollect.Api.Forms;

/// <summary>Uma pesquisa no painel do site: publicada ou não, e se há rascunho do editor.</summary>
public sealed record SiteFormItem(FormSummary Summary, bool Published, DateTime? DraftUpdatedAt);

/// <summary>O que o editor do site abre: a cópia de trabalho (rascunho ou versão atual) e o estado.</summary>
public sealed record EditorState(Guid FormId, FormDefinition Definition, FormRole Role, int PublishedVersion, bool Published,
    bool HasDraft, DateTime? DraftUpdatedAt, string Code);

/// <summary>Resultado de publicar pelo site.</summary>
public sealed record SitePublishResult(int Version, bool NewVersion, List<string> StructuralChanges);

/// <summary>
/// Criar e editar pesquisas pelo site. O questionário é o mesmo .milacollect do app; o rascunho fica em Form.DraftJson
/// e só vira versão ao publicar. Regra de versão: a primeira publicação é a versão 1; depois, qualquer mudança publicada
/// vira uma versão nova (assim os aparelhos que já baixaram recebem a atualização) e o editor avisa quando a mudança
/// altera a estrutura dos dados (as mesmas regras do editor do app).
/// </summary>
public sealed class FormEditorService(AppDbContext db, FormService forms)
{
    public const int MaxQuestions = 2000;

    // ===================== Lista do painel =====================

    public async Task<List<SiteFormItem>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        var all = await forms.ListForUserAsync(userId, ct);
        var ids = all.Select(f => f.Id).ToList();
        var info = await db.Forms.Where(f => ids.Contains(f.Id))
            .Select(f => new { f.Id, Published = db.FormVersions.Any(v => v.FormId == f.Id), f.DraftUpdatedAt })
            .ToDictionaryAsync(x => x.Id, ct);
        return all.Select(f => info.TryGetValue(f.Id, out var i)
                ? new SiteFormItem(f, i.Published, FormService.CanEdit(f.Role) ? i.DraftUpdatedAt : null)
                : new SiteFormItem(f, true, null))
            .ToList();
    }

    // ===================== Abrir =====================

    public async Task<EditorState> OpenAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, ct: ct);
        if (!FormService.CanEdit(role)) throw FormException.Forbidden("Só o dono e os editores podem editar esta pesquisa.");
        var current = await forms.CurrentVersionAsync(formId, ct);

        FormDefinition? def = null;
        if (form.DraftJson is { } draft) def = FormService.ParseDefinition(draft);
        if (def is null && current is not null) def = FormService.ParseDefinition(current.DefinitionJson);
        def ??= NewDefinition(form.ClientFormId, form.Title, null);
        Normalize(def);
        def.Id = form.ClientFormId;

        return new EditorState(form.Id, def, role!.Value, current?.Version ?? 0, current is not null,
            form.DraftJson is not null, form.DraftUpdatedAt, form.Code);
    }

    /// <summary>A versão publicada (para comparar a estrutura); null se ainda não publicou.</summary>
    public async Task<FormDefinition?> PublishedAsync(Guid formId, CancellationToken ct = default) =>
        await forms.DefinitionAsync(formId, ct);

    // ===================== Criar, importar, duplicar =====================

    public async Task<Guid> CreateAsync(User me, string? title, CancellationToken ct = default)
    {
        var def = NewDefinition(Guid.NewGuid().ToString(), string.IsNullOrWhiteSpace(title) ? "" : title.Trim(), me.Name);
        return await CreateFromAsync(me, def, ct);
    }

    /// <summary>Importa um .milacollect como pesquisa nova (rascunho). Se a conta já tem o mesmo id, ganha um id novo.</summary>
    public async Task<Guid> ImportAsync(User me, string json, CancellationToken ct = default)
    {
        if (json.Length > FormService.MaxDefinitionChars) throw new FormException("arquivo_grande", "O arquivo é grande demais.");
        var parsed = FormFileCodec.Parse(json);
        if (!parsed.Success) throw new FormException("arquivo_invalido", parsed.Error!);
        var def = parsed.Form!;
        if (await db.Forms.AnyAsync(f => f.OwnerId == me.Id && f.ClientFormId == def.Id, ct))
            def.Id = Guid.NewGuid().ToString();
        def.Version = 1;
        return await CreateFromAsync(me, def, ct);
    }

    public async Task<Guid> DuplicateAsync(Guid formId, User me, CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, me.Id, allowPublic: true, ct: ct);
        if (!FormService.CanEdit(role)) throw FormException.Forbidden("Só o dono e os editores podem duplicar esta pesquisa.");
        var def = (form.DraftJson is { } d ? FormService.ParseDefinition(d) : null) ?? await forms.DefinitionAsync(formId, ct)
                  ?? throw FormException.NotFound("Esta pesquisa ainda não tem questionário.");
        def.Id = Guid.NewGuid().ToString();
        def.Version = 1;
        def.Title = FormService.Trim($"{def.Title} (cópia)", 300)!;
        def.Author = me.Name;
        def.CreatedAt = DateTime.UtcNow;
        return await CreateFromAsync(me, def, ct);
    }

    private async Task<Guid> CreateFromAsync(User me, FormDefinition def, CancellationToken ct)
    {
        Normalize(def);
        await forms.EnsureFormQuotaAsync(me.Id, ct);
        var form = new Form
        {
            ClientFormId = def.Id,
            OwnerId = me.Id,
            Title = FormService.Trim(def.Title, 300) ?? "Pesquisa sem título",
            Description = FormService.Trim(def.Description, 2000),
            CurrentVersion = 1,
            Code = await forms.NewCodeAsync(ct),
            DraftJson = FormFileCodec.Serialize(def),
            DraftUpdatedAt = DateTime.UtcNow
        };
        form.Members.Add(new FormMember { UserId = me.Id, Role = FormRole.Owner });
        db.Forms.Add(form);
        await db.SaveChangesAsync(ct);
        return form.Id;
    }

    // ===================== Rascunho =====================

    public async Task<DateTime> SaveDraftAsync(Guid formId, Guid userId, FormDefinition def, CancellationToken ct = default)
    {
        var form = await EditableAsync(formId, userId, ct);
        def.Id = form.ClientFormId;
        Normalize(def);
        if (def.AllQuestions().Count() > MaxQuestions) throw new FormException("grande_demais", $"Limite de {MaxQuestions} perguntas.");
        var json = FormFileCodec.Serialize(def);
        if (json.Length > FormService.MaxDefinitionChars) throw new FormException("grande_demais", "O questionário ficou grande demais.");
        form.DraftJson = json;
        form.DraftUpdatedAt = DateTime.UtcNow;
        // Antes da primeira publicação, o título do painel acompanha o rascunho.
        if (!await db.FormVersions.AnyAsync(v => v.FormId == formId, ct))
        {
            form.Title = FormService.Trim(def.Title, 300) ?? "Pesquisa sem título";
            form.Description = FormService.Trim(def.Description, 2000);
        }
        await db.SaveChangesAsync(ct);
        return form.DraftUpdatedAt.Value;
    }

    public async Task DiscardDraftAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var form = await EditableAsync(formId, userId, ct);
        if (!await db.FormVersions.AnyAsync(v => v.FormId == formId, ct))
            throw new FormException("sem_versao", "Esta pesquisa ainda não foi publicada: não há versão para voltar. Para desistir, exclua a pesquisa.");
        form.DraftJson = null;
        form.DraftUpdatedAt = null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Exclui uma pesquisa criada no site que nunca foi publicada nem tem respostas (só o dono).</summary>
    public async Task DeleteUnpublishedAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, ct: ct);
        if (role != FormRole.Owner) throw FormException.Forbidden("Só o dono exclui a pesquisa.");
        if (await db.FormVersions.AnyAsync(v => v.FormId == formId, ct) || await db.Responses.AnyAsync(r => r.FormId == formId, ct))
            throw new FormException("publicada", "Só dá para excluir pelo site uma pesquisa que ainda não foi publicada.");
        db.Forms.Remove(form);
        await db.SaveChangesAsync(ct);
    }

    // ===================== Publicar =====================

    /// <summary>Problemas que impedem publicar (as mesmas regras do app).</summary>
    public static List<string> Problems(FormDefinition def)
    {
        var problems = FormValidator.Validate(def);
        // Título: o Validate já cobre o vazio; aqui entra o limite de tamanho (só para publicar).
        if (!string.IsNullOrWhiteSpace(def.Title) && FormValidator.TitleProblem(def.Title) is { } t) problems.Insert(0, t);
        return problems;
    }

    /// <summary>Mudanças de estrutura em relação à versão publicada (vazia se é a primeira publicação).</summary>
    public static List<string> Changes(FormDefinition? published, FormDefinition def) =>
        published is null ? new() : FormValidator.StructuralChanges(published, def);

    public async Task<SitePublishResult> PublishAsync(Guid formId, User me, FormDefinition def, CancellationToken ct = default)
    {
        var form = await EditableAsync(formId, me.Id, ct);
        def.Id = form.ClientFormId;
        Normalize(def);
        var problems = Problems(def);
        if (problems.Count > 0)
            throw new FormException("incompleta", "Corrija antes de publicar: " + string.Join(" ", problems.Take(3)));

        var current = await forms.CurrentVersionAsync(formId, ct);
        var published = current is null ? null : FormService.ParseDefinition(current.DefinitionJson);
        var changes = Changes(published, def);
        if (published is not null && FormJson.Serialize(Comparable(published)) == FormJson.Serialize(Comparable(def)))
        {
            form.DraftJson = null;
            form.DraftUpdatedAt = null;
            await db.SaveChangesAsync(ct);
            return new SitePublishResult(current!.Version, false, changes);
        }

        var version = current is null ? 1 : current.Version + 1;
        def.Version = version;
        def.Author ??= me.Name;
        def.CreatedAt ??= DateTime.UtcNow;
        var json = FormFileCodec.Serialize(def);
        await forms.SaveVersionAsync(form, me.Id, version, FormDefinition.CurrentSchemaVersion, json, def, ct);
        form.DraftJson = null;
        form.DraftUpdatedAt = null;
        await db.SaveChangesAsync(ct);
        return new SitePublishResult(version, true, changes);
    }

    /// <summary>.milacollect para baixar: o rascunho (se pedir e houver) ou a versão publicada.</summary>
    public async Task<(string Json, string FileName)> ExportAsync(Guid formId, Guid userId, bool draft, CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, allowPublic: true, ct: ct);
        FormDefinition? def = null;
        if (draft && FormService.CanEdit(role) && form.DraftJson is { } d) def = FormService.ParseDefinition(d);
        def ??= await forms.DefinitionAsync(formId, ct);
        if (def is null && FormService.CanEdit(role) && form.DraftJson is { } d2) def = FormService.ParseDefinition(d2);
        if (def is null) throw FormException.NotFound("Esta pesquisa ainda não tem questionário.");
        def.Id = form.ClientFormId;
        var name = (Slug.Make(def.Title, 50, '-') is { Length: > 0 } s ? s : "questionario") + $"-v{def.Version}" + MilaCollect.Services.FormFile.Extension;
        return (FormFileCodec.Serialize(def), name);
    }

    // ===================== Utilidades =====================

    private async Task<Form> EditableAsync(Guid formId, Guid userId, CancellationToken ct)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, ct: ct);
        if (!FormService.CanEdit(role)) throw FormException.Forbidden("Só o dono e os editores podem editar esta pesquisa.");
        return form;
    }

    public static FormDefinition NewDefinition(string id, string title, string? author) => new()
    {
        Id = id,
        Title = title,
        Author = author,
        CreatedAt = DateTime.UtcNow,
        Version = 1,
        Blocks = [new FormBlock { Title = "Bloco 1", Questions = [] }]
    };

    /// <summary>Listas nunca nulas (o JSON pode vir sem elas).</summary>
    public static void Normalize(FormDefinition def)
    {
        def.Title ??= "";
        def.Description ??= "";
        def.Blocks ??= new();
        if (def.Blocks.Count == 0) def.Blocks.Add(new FormBlock { Title = "Bloco 1" });
        foreach (var b in def.Blocks)
        {
            b.Title ??= "";
            b.Questions ??= new();
            foreach (var q in b.Questions) q.Options ??= new();
        }
        def.SchemaVersion = FormDefinition.CurrentSchemaVersion;
    }

    /// <summary>Para saber se mudou algo: ignora versão, datas e autor.</summary>
    private static FormDefinition Comparable(FormDefinition def)
    {
        var c = def.Clone();
        c.Version = 0;
        c.CreatedAt = null;
        c.Author = null;
        return c;
    }
}
