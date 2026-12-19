using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>
/// Pesquisas guardadas no aparelho (tabela LocalForm), com cache em memória.
/// Chame <see cref="EnsureLoadedAsync"/> antes de usar os métodos síncronos (Get...).
/// </summary>
public class FormRepository
{
    private static FormRepository? _instance;
    public static FormRepository Instance => _instance ??= new FormRepository();

    private readonly Dictionary<string, LocalForm> _forms = new();
    private readonly Dictionary<string, FormDefinition> _definitions = new();
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private bool _loaded;

    /// <summary>Id usado pelo FormRunnerPage no modo pré-visualização do editor.</summary>
    public const string PreviewId = "__preview__";

    /// <summary>Questionário em edição, aplicado em modo teste (nada é salvo).</summary>
    public FormDefinition? PreviewDefinition { get; set; }

    /// <summary>Disparado quando alguma pesquisa é criada, alterada ou removida.</summary>
    public event EventHandler? Changed;

    /// <summary>Questionários .milacollect que acompanham o app (Resources/Raw).</summary>
    private static readonly string[] EmbeddedFormAssets = { "forms/exemplo-milacollect.milacollect" };

    /// <summary>
    /// Pesquisas que vinham embutidas e saíram do app (1.5.1: a da UNIR, que é da pesquisa da Mileni).
    /// Quem já tem continua com ela e com as respostas: na abertura ela só deixa de ser "Embutida" e passa a
    /// "Importada" (não editável, pode duplicar e excluir de verdade). Instalações novas não a recebem.
    /// </summary>
    private static readonly string[] FormerEmbeddedIds = { "f0a9aef2-99ac-49bc-b738-38ebad52e56f" };

    /// <summary>
    /// Pesquisas embutidas que saíram do app (eram só de teste). Na abertura, a pesquisa e as respostas
    /// dela são apagadas, uma única vez. Antes, uma cópia em JSON fica em AppDataDirectory/backup.
    /// </summary>
    private static readonly string[] RetiredFormIds = { "cacau-rastreabilidade" };

    private FormRepository() { }

    private static async Task RemoveRetiredFormsAsync()
    {
        foreach (var id in RetiredFormIds)
        {
            var key = $"retired_removed_{id}";
            if (Preferences.Default.Get(key, false)) continue;
            try
            {
                var db = DatabaseService.Instance;
                var form = (await db.GetAllFormsAsync()).FirstOrDefault(f => f.Id == id);
                var responses = await db.GetResponsesForFormAsync(id);
                if (form != null || responses.Count > 0)
                {
                    var dir = Path.Combine(FileSystem.AppDataDirectory, "backup");
                    Directory.CreateDirectory(dir);
                    var backup = System.Text.Json.JsonSerializer.Serialize(new { form, responses },
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    await File.WriteAllTextAsync(Path.Combine(dir, $"{id}_{DateTime.Now:yyyyMMdd-HHmmss}.json"), backup);

                    await db.DeleteResponsesForFormAsync(id);
                    if (form != null) await db.DeleteFormAsync(id);
                }
                Preferences.Default.Set(key, true);
            }
            catch
            {
                // Tenta de novo na próxima abertura.
            }
        }
    }

    public async Task EnsureLoadedAsync()
    {
        if (_loaded) return;
        await _loadLock.WaitAsync();
        try
        {
            if (_loaded) return;

            await RemoveRetiredFormsAsync();

            var stored = await DatabaseService.Instance.GetAllFormsAsync();
            foreach (var f in stored) _forms[f.Id] = f;

            foreach (var id in FormerEmbeddedIds)
            {
                if (_forms.TryGetValue(id, out var former) && former.Origin == FormOrigin.Embedded)
                {
                    former.Origin = FormOrigin.Imported;
                    former.IsEditable = false;
                    await DatabaseService.Instance.SaveFormAsync(former);
                }
            }

            // Grava as pesquisas embutidas que ainda não existem (ou atualiza, se o arquivo tiver versão maior).
            var seeds = new List<FormDefinition>();
            foreach (var asset in EmbeddedFormAssets)
            {
                try
                {
                    using var stream = await FileSystem.OpenAppPackageFileAsync(asset);
                    using var reader = new StreamReader(stream);
                    var parsed = FormFileService.Parse(await reader.ReadToEndAsync());
                    if (parsed.Form != null) seeds.Add(parsed.Form);
                }
                catch
                {
                    // Arquivo embutido ausente: segue só com as pesquisas do código.
                }
            }

            foreach (var seed in seeds)
            {
                seed.Version = Math.Max(1, seed.Version);
                seed.Author ??= "MilaCollect";
                seed.CreatedAt ??= DateTime.Now;

                if (_forms.TryGetValue(seed.Id, out var existing))
                {
                    // Nova versão de uma pesquisa embutida veio com o app: atualiza no lugar
                    // (mesmo id; respostas e arquivamento ficam como estão).
                    if (existing.Origin == FormOrigin.Embedded && seed.Version > existing.Version)
                    {
                        Fill(existing, seed);
                        await DatabaseService.Instance.SaveFormAsync(existing);
                    }
                    continue;
                }

                var local = new LocalForm
                {
                    Id = seed.Id,
                    Origin = FormOrigin.Embedded,
                    IsEditable = false,
                    AuthorName = seed.Author,
                    CreatedAt = DateTime.Now,
                };
                Fill(local, seed);
                await DatabaseService.Instance.SaveFormAsync(local);
                _forms[local.Id] = local;
            }

            _loaded = true;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    // ===================== Leitura =====================

    /// <summary>Pesquisas visíveis (não arquivadas), embutidas primeiro e depois as mais recentes.</summary>
    public List<LocalForm> GetAll() => _forms.Values
        .Where(f => !f.IsArchived)
        .OrderBy(f => f.Origin == FormOrigin.Embedded ? 0 : 1)
        .ThenByDescending(f => f.UpdatedAt)
        .ToList();

    public LocalForm? Get(string? id) => id != null && _forms.TryGetValue(id, out var f) ? f : null;

    /// <summary>Definição da pesquisa (também de arquivadas, para exibir respostas antigas).</summary>
    public FormDefinition? GetDefinition(string? id)
    {
        if (id is null) return null;
        if (_definitions.TryGetValue(id, out var def)) return def;
        if (!_forms.TryGetValue(id, out var form)) return null;

        try
        {
            def = FormJson.Deserialize<FormDefinition>(form.DefinitionJson);
        }
        catch
        {
            def = null;
        }
        if (def is null) return null;

        def.Id = form.Id;
        def.Version = form.Version;
        _definitions[id] = def;
        return def;
    }

    public async Task<FormDefinition?> GetDefinitionAsync(string? id)
    {
        await EnsureLoadedAsync();
        return GetDefinition(id);
    }

    // ===================== Gravação =====================

    private static void Fill(LocalForm local, FormDefinition def)
    {
        def.Id = local.Id;
        def.SchemaVersion = FormDefinition.CurrentSchemaVersion;
        local.Title = def.Title;
        local.Description = def.Description;
        local.Version = Math.Max(1, def.Version);
        def.Version = local.Version;
        local.AuthorName = def.Author ?? local.AuthorName;
        local.DefinitionJson = FormJson.Serialize(def);
        local.UpdatedAt = DateTime.Now;
    }

    /// <summary>Grava a definição na pesquisa existente (ou cria, se <paramref name="local"/> for nova).</summary>
    public async Task SaveAsync(LocalForm local, FormDefinition def)
    {
        await EnsureLoadedAsync();
        if (local.CreatedAt == default) local.CreatedAt = DateTime.Now;
        Fill(local, def);
        await DatabaseService.Instance.SaveFormAsync(local);
        _forms[local.Id] = local;
        _definitions[local.Id] = def.Clone();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cria uma pesquisa nova neste aparelho, com um bloco vazio.</summary>
    public async Task<LocalForm> CreateAsync()
    {
        var author = AuthService.Instance.CurrentUserLabel;
        var def = new FormDefinition
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "Nova pesquisa",
            Description = "",
            Author = author,
            CreatedAt = DateTime.Now,
            Blocks = { new FormBlock { Title = "Bloco 1" } }
        };
        var local = new LocalForm
        {
            Id = def.Id,
            Origin = FormOrigin.Local,
            IsEditable = true,
            AuthorName = author,
            CreatedAt = DateTime.Now
        };
        await SaveAsync(local, def);
        return local;
    }

    /// <summary>Cria uma cópia editável (novo id), começando na versão 1.</summary>
    public async Task<LocalForm?> DuplicateAsync(string id)
    {
        var source = await GetDefinitionAsync(id);
        if (source is null) return null;

        var author = AuthService.Instance.CurrentUserLabel;
        var def = source.Clone();
        def.Id = Guid.NewGuid().ToString("N");
        def.Title = $"{source.Title} (cópia)";
        def.Version = 1;
        def.Author = author;
        def.CreatedAt = DateTime.Now;

        var local = new LocalForm
        {
            Id = def.Id,
            Origin = FormOrigin.Local,
            IsEditable = true,
            AuthorName = author,
            CreatedAt = DateTime.Now
        };
        await SaveAsync(local, def);
        return local;
    }

    /// <summary>
    /// Remove a pesquisa e as respostas dela. Pesquisas embutidas são só arquivadas
    /// (senão voltariam na próxima abertura do app).
    /// </summary>
    public async Task DeleteAsync(string id)
    {
        await EnsureLoadedAsync();
        if (!_forms.TryGetValue(id, out var local)) return;

        await DatabaseService.Instance.DeleteResponsesForFormAsync(id);

        if (local.Origin == FormOrigin.Embedded)
        {
            local.IsArchived = true;
            await DatabaseService.Instance.SaveFormAsync(local);
        }
        else
        {
            await DatabaseService.Instance.DeleteFormAsync(id);
            _forms.Remove(id);
            _definitions.Remove(id);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetArchivedAsync(string id, bool archived)
    {
        await EnsureLoadedAsync();
        if (!_forms.TryGetValue(id, out var local)) return;
        local.IsArchived = archived;
        await DatabaseService.Instance.SaveFormAsync(local);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ===================== Servidor =====================

    /// <summary>Guarda o vínculo com a pesquisa do servidor (id, versão publicada e visibilidade). null = mantém.</summary>
    public async Task SetServerInfoAsync(string id, string? serverId, int? publishedVersion, string? visibility)
    {
        await EnsureLoadedAsync();
        if (!_forms.TryGetValue(id, out var local)) return;
        if (serverId is not null) local.ServerId = serverId;
        if (publishedVersion is not null) local.PublishedVersion = publishedVersion;
        if (visibility is not null) local.Visibility = visibility;
        await DatabaseService.Instance.SaveFormAsync(local);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Grava uma pesquisa baixada do servidor. Já existe no aparelho: atualiza no lugar se a do servidor for mais nova
    /// (mesmo id; respostas mantidas, cada uma com a sua versão). Nova: Origin = Downloaded; editável só para dono/editor.
    /// </summary>
    public async Task<(LocalForm Form, bool Created, bool Updated)> SaveDownloadedAsync(FormDefinition def, string serverId, bool canEdit)
    {
        await EnsureLoadedAsync();
        def.Version = Math.Max(1, def.Version);
        if (_forms.TryGetValue(def.Id, out var existing))
        {
            existing.ServerId = serverId;
            existing.IsArchived = false;
            bool updated = def.Version > existing.Version;
            if (updated)
            {
                if (existing.Origin == FormOrigin.Downloaded) existing.IsEditable = canEdit;
                existing.PublishedVersion = def.Version;
                await SaveAsync(existing, def);
            }
            else
            {
                await DatabaseService.Instance.SaveFormAsync(existing);
                Changed?.Invoke(this, EventArgs.Empty);
            }
            return (existing, false, updated);
        }

        var local = new LocalForm
        {
            Id = def.Id,
            Origin = FormOrigin.Downloaded,
            IsEditable = canEdit,
            AuthorName = def.Author,
            ServerId = serverId,
            PublishedVersion = def.Version,
            CreatedAt = DateTime.Now
        };
        await SaveAsync(local, def);
        return (local, true, false);
    }
}
