using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>Cabeçalho do arquivo de transferência (manifest.json).</summary>
public class BackupManifest
{
    public const string FormatName = "milacollect-backup";
    public const int CurrentVersion = 1;
    public const string Extension = ".milabackup";

    public string Formato { get; set; } = FormatName;
    public int Versao { get; set; } = CurrentVersion;
    public DateTime CriadoEm { get; set; }
    public string? AparelhoId { get; set; }
    public string? AparelhoNome { get; set; }
    public string? PesquisaId { get; set; }
    public string? PesquisaTitulo { get; set; }
    public int PesquisaVersao { get; set; }
    public int Respostas { get; set; }
    public int Finalizadas { get; set; }
    public int EmAndamento { get; set; }
    public int Recusas { get; set; }
    public int Fotos { get; set; }
    public int Audios { get; set; }
}

/// <summary>Uma resposta no arquivo de transferência (responses.json). Mídia em media/{uid}/.</summary>
public class BackupResponse
{
    public string Uid { get; set; } = "";
    public int OriginalId { get; set; }
    public string FormId { get; set; } = "";
    public int FormVersion { get; set; }
    public string RespondentName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? SyncedAt { get; set; }
    public bool IsDraft { get; set; }
    public int DraftBlockIndex { get; set; }
    public bool Refused { get; set; }
    public string AnswersJson { get; set; } = "{}";
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public List<string> Media { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime Stamp => UpdatedAt ?? CreatedAt;
}

public enum BackupItemStatus { New, Updated, Same, LocalIsNewer }

/// <summary>Conteúdo lido do .milabackup, já comparado com o que existe neste aparelho.</summary>
public class BackupPreview
{
    public string Path { get; init; } = "";
    public string? Error { get; init; }
    public BackupManifest? Manifest { get; init; }
    public FormDefinition? Form { get; init; }
    public List<BackupResponse> Responses { get; init; } = new();
    public Dictionary<string, BackupItemStatus> Status { get; init; } = new();
    public LocalForm? ExistingForm { get; init; }

    public bool Success => Error is null && Form != null;
    public int Finished => Responses.Count(r => !r.IsDraft && !r.Refused);
    public int Drafts => Responses.Count(r => r.IsDraft);
    public int Refusals => Responses.Count(r => !r.IsDraft && r.Refused);
    public int Photos => Responses.Sum(r => r.Media.Count(m => !IsAudio(m)));
    public int Audios => Responses.Sum(r => r.Media.Count(IsAudio));
    public int Count(BackupItemStatus s) => Status.Values.Count(v => v == s);

    public static bool IsAudio(string file) => file.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase);
}

public class BackupImportResult
{
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Same { get; set; }
    public int KeptLocal { get; set; }
    public bool FormCreated { get; set; }
}

/// <summary>
/// Transferir respostas entre aparelhos (.milabackup): um .zip com manifest.json, o questionário (.milacollect),
/// responses.json (finalizadas, em andamento e recusas) e a pasta media/. Na importação, a resposta é
/// identificada pelo ResponseUid: não duplica; se existir nos dois, vale a alterada por último (UpdatedAt).
/// Fotos e áudios ganham o nome do id local (r{id}_...) e as referências nas respostas são reescritas.
/// </summary>
public static partial class BackupService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const string ManifestEntry = "manifest.json";
    private const string FormEntry = "questionario.milacollect";
    private const string ResponsesEntry = "responses.json";
    private const string MediaPrefix = "media/";

    /// <summary>O arquivo é um .zip (e portanto, para o app, um .milabackup)?</summary>
    public static bool LooksLikeBackup(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[2];
            return fs.Read(head) == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
        }
        catch
        {
            return false;
        }
    }

    // ===================== Criar =====================

    /// <summary>Cria o .milabackup de uma pesquisa (todas as respostas deste aparelho) no cache. Devolve o caminho.</summary>
    public static async Task<(string Path, string FileName, BackupManifest Manifest)> CreateAsync(FormDefinition form)
    {
        var responses = await DatabaseService.Instance.GetResponsesForFormAsync(form.Id);
        var items = new List<BackupResponse>();
        foreach (var r in responses)
        {
            if (string.IsNullOrEmpty(r.ResponseUid)) await DatabaseService.Instance.SaveResponseAsync(r); // ganha o uid
            var folder = System.IO.Path.Combine(MediaService.Root, r.Id.ToString());
            items.Add(new BackupResponse
            {
                Uid = r.ResponseUid!,
                OriginalId = r.Id,
                FormId = r.FormId,
                FormVersion = r.EffectiveFormVersion,
                RespondentName = r.RespondentName,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt,
                SyncedAt = r.SyncedAt,
                IsDraft = r.IsDraft,
                DraftBlockIndex = r.DraftBlockIndex,
                Refused = r.Refused,
                AnswersJson = r.AnswersJson,
                DeviceId = r.DeviceId,
                DeviceName = r.DeviceName,
                Media = Directory.Exists(folder)
                    ? Directory.GetFiles(folder).Select(f => System.IO.Path.GetFileName(f)!).OrderBy(n => n).ToList()
                    : new()
            });
        }

        var manifest = new BackupManifest
        {
            CriadoEm = DateTime.Now,
            AparelhoId = DeviceIdentity.Id,
            AparelhoNome = DeviceIdentity.Name,
            PesquisaId = form.Id,
            PesquisaTitulo = form.Title,
            PesquisaVersao = form.Version,
            Respostas = items.Count,
            Finalizadas = items.Count(i => !i.IsDraft && !i.Refused),
            EmAndamento = items.Count(i => i.IsDraft),
            Recusas = items.Count(i => !i.IsDraft && i.Refused),
            Fotos = items.Sum(i => i.Media.Count(m => !BackupPreview.IsAudio(m))),
            Audios = items.Sum(i => i.Media.Count(BackupPreview.IsAudio))
        };

        var dir = System.IO.Path.Combine(FileSystem.CacheDirectory, "transferir");
        if (Directory.Exists(dir))
            foreach (var old in Directory.GetFiles(dir)) { try { File.Delete(old); } catch { } }
        Directory.CreateDirectory(dir);
        var baseName = (Slug.Make(form.Title, 40, '-') is { Length: > 0 } s ? s : "pesquisa")
                       + $"_{Slug.Make(DeviceIdentity.Name, 20, '-')}_{DateTime.Now:yyyyMMdd-HHmm}";
        var fileName = baseName + BackupManifest.Extension;
        var path = System.IO.Path.Combine(dir, fileName);

        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            WriteText(zip, ManifestEntry, JsonSerializer.Serialize(manifest, Json));
            WriteText(zip, FormEntry, FormFileService.Serialize(form));
            WriteText(zip, ResponsesEntry, JsonSerializer.Serialize(items, Json));
            foreach (var item in items)
                foreach (var name in item.Media)
                {
                    var src = System.IO.Path.Combine(MediaService.Root, item.OriginalId.ToString(), name);
                    if (File.Exists(src))
                        zip.CreateEntryFromFile(src, $"{MediaPrefix}{item.Uid}/{name}", CompressionLevel.NoCompression);
                }
        });
        return (path, fileName, manifest);
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
        writer.Write(text);
    }

    private static string? ReadText(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    // ===================== Ler e comparar =====================

    public static async Task<BackupPreview> ReadAsync(string path)
    {
        await FormRepository.Instance.EnsureLoadedAsync();
        try
        {
            return await Task.Run(async () =>
            {
                using var zip = ZipFile.OpenRead(path);
                var manifestText = ReadText(zip, ManifestEntry);
                var manifest = manifestText is null ? null : JsonSerializer.Deserialize<BackupManifest>(manifestText, Json);
                if (manifest is null || manifest.Formato != BackupManifest.FormatName)
                    return Fail(path, "O arquivo não é uma transferência de respostas do MilaCollect (.milabackup).");
                if (manifest.Versao > BackupManifest.CurrentVersion)
                    return Fail(path, "Este arquivo foi gerado por uma versão mais nova do MilaCollect. Atualize o app para importá-lo.");

                var formText = ReadText(zip, FormEntry);
                var parsed = formText is null ? null : FormFileService.Parse(formText);
                if (parsed is null || !parsed.Success)
                    return Fail(path, parsed?.Error ?? "O arquivo não traz o questionário da pesquisa.");

                var responses = JsonSerializer.Deserialize<List<BackupResponse>>(ReadText(zip, ResponsesEntry) ?? "[]", Json) ?? new();
                // Identificador precisa ser um GUID: ele entra no caminho das fotos dentro do arquivo.
                responses = responses.Where(r => Guid.TryParse(r.Uid, out _)).GroupBy(r => r.Uid).Select(g => g.OrderByDescending(r => r.Stamp).First()).ToList();

                // Só conta a mídia que está mesmo no arquivo e com nome seguro (sem pastas, "..", caminho absoluto):
                // um .milabackup montado de propósito não pode gravar fora da pasta de mídia do app.
                var entries = zip.Entries.Select(e => e.FullName).ToHashSet();
                foreach (var r in responses)
                    r.Media = (r.Media ?? new()).Where(m => IsSafeMediaName(m) && entries.Contains($"{MediaPrefix}{r.Uid}/{m}")).ToList();

                var status = new Dictionary<string, BackupItemStatus>();
                foreach (var r in responses)
                {
                    var local = await DatabaseService.Instance.GetResponseByUidAsync(r.Uid);
                    status[r.Uid] = local is null ? BackupItemStatus.New
                        : SameContent(local, r) ? BackupItemStatus.Same
                        : r.Stamp > (local.UpdatedAt ?? local.CreatedAt) ? BackupItemStatus.Updated
                        : BackupItemStatus.LocalIsNewer;
                }

                return new BackupPreview
                {
                    Path = path,
                    Manifest = manifest,
                    Form = parsed.Form,
                    Responses = responses,
                    Status = status,
                    ExistingForm = FormRepository.Instance.Get(parsed.Form!.Id)
                };
            });
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
        {
            return Fail(path, "Não foi possível ler o arquivo (conteúdo inválido ou corrompido).");
        }
    }

    private static BackupPreview Fail(string path, string error) => new() { Path = path, Error = error };

    private static bool SameContent(SavedResponse local, BackupResponse r) =>
        (local.UpdatedAt ?? local.CreatedAt) == r.Stamp && local.IsDraft == r.IsDraft && local.Refused == r.Refused
        && NormalizeAnswers(local.AnswersJson, local.Id) == NormalizeAnswers(r.AnswersJson, r.OriginalId);

    /// <summary>Respostas com os nomes de arquivo sem o id local (r12_ → r_), para comparar entre aparelhos.</summary>
    private static string NormalizeAnswers(string json, int id) =>
        Regex.Replace(json ?? "", $@"(?<![A-Za-z0-9_])r{id}_", "r_");

    // ===================== Importar =====================

    public static async Task<BackupImportResult> ImportAsync(BackupPreview preview)
    {
        if (!preview.Success) throw new InvalidOperationException(preview.Error);
        var result = new BackupImportResult();
        var form = preview.Form!;

        // A pesquisa não existe aqui: entra como importada (só para aplicar). Se existe, fica como está:
        // cada resposta guarda a versão do questionário em que foi coletada.
        if (FormRepository.Instance.Get(form.Id) is null)
        {
            var local = new LocalForm
            {
                Id = form.Id,
                Origin = FormOrigin.Imported,
                IsEditable = false,
                AuthorName = form.Author,
                CreatedAt = DateTime.Now
            };
            await FormRepository.Instance.SaveAsync(local, form);
            result.FormCreated = true;
        }
        else if (FormRepository.Instance.Get(form.Id) is { IsArchived: true })
        {
            await FormRepository.Instance.SetArchivedAsync(form.Id, false); // estava oculta: volta a aparecer
        }

        using var zip = ZipFile.OpenRead(preview.Path);
        foreach (var r in preview.Responses)
        {
            var status = preview.Status.GetValueOrDefault(r.Uid, BackupItemStatus.New);
            switch (status)
            {
                case BackupItemStatus.Same: result.Same++; continue;
                case BackupItemStatus.LocalIsNewer: result.KeptLocal++; continue;
            }

            var target = await DatabaseService.Instance.GetResponseByUidAsync(r.Uid) ?? new SavedResponse();
            bool isNew = target.Id == 0;
            target.FormId = form.Id;
            target.FormVersion = r.FormVersion;
            target.RespondentName = r.RespondentName;
            target.CreatedAt = r.CreatedAt;
            target.UpdatedAt = r.UpdatedAt;
            target.SyncedAt = r.SyncedAt;
            target.IsDraft = r.IsDraft;
            target.DraftBlockIndex = r.DraftBlockIndex;
            target.Refused = r.Refused;
            target.ResponseUid = r.Uid;
            target.DeviceId = r.DeviceId;
            target.DeviceName = r.DeviceName;
            target.AnswersJson = "{}";
            await DatabaseService.Instance.SaveResponseAsync(target); // garante o Id local

            // Mídia: media/{uid}/r{idOrigem}_x → media/{idLocal}/r{idLocal}_x
            MediaService.DeleteForResponse(target.Id);
            foreach (var name in r.Media)
            {
                if (!IsSafeMediaName(name)) continue;
                var folder = System.IO.Path.GetFullPath(MediaService.Folder(target.Id));
                var entry = zip.GetEntry($"{MediaPrefix}{r.Uid}/{name}");
                if (entry is null) continue;
                var destination = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, Rename(name, r.OriginalId, target.Id)));
                // Defesa extra: o arquivo final tem de ficar dentro da pasta desta resposta.
                if (!destination.StartsWith(folder.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar,
                        StringComparison.Ordinal))
                    continue;
                entry.ExtractToFile(destination, overwrite: true);
            }
            target.AnswersJson = RewriteReferences(r.AnswersJson, r.OriginalId, target.Id);
            await DatabaseService.Instance.SaveResponseAsync(target);

            if (isNew) result.Added++; else result.Updated++;
        }
        return result;
    }

    /// <summary>Nome de arquivo de mídia simples (letras, números, ponto, hífen e sublinhado; sem pastas nem "..").</summary>
    internal static bool IsSafeMediaName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 200 && name == System.IO.Path.GetFileName(name)
        && !name.StartsWith('.') && !name.Contains("..")
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private static string Rename(string file, int oldId, int newId) =>
        Regex.Replace(file, $@"^r{oldId}_", $"r{newId}_");

    private static string RewriteReferences(string answersJson, int oldId, int newId) =>
        oldId == newId ? answersJson : Regex.Replace(answersJson ?? "{}", $@"(?<![A-Za-z0-9_])r{oldId}_", $"r{newId}_");
}
