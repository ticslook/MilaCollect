using System.Text.Json;
using System.Text.Json.Serialization;
using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>
/// Arquivo de questionário (.milacollect): JSON com cabeçalho em português e o FormDefinition em "formulario".
/// {"formato":"milacollect-form","versaoEsquema":1,"id":"...","versao":1,"autor":"...","criadoEm":"...","formulario":{...}}
/// </summary>
public class FormFile
{
    public const string FormatName = "milacollect-form";
    public const string Extension = ".milacollect";

    [JsonPropertyName("formato")] public string? Formato { get; set; }
    [JsonPropertyName("versaoEsquema")] public int VersaoEsquema { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("versao")] public int Versao { get; set; }
    [JsonPropertyName("autor")] public string? Autor { get; set; }
    [JsonPropertyName("criadoEm")] public DateTime? CriadoEm { get; set; }
    [JsonPropertyName("exportadoEm")] public DateTime? ExportadoEm { get; set; }
    [JsonPropertyName("formulario")] public FormDefinition? Formulario { get; set; }
}

public class FormFileParseResult
{
    public FormDefinition? Form { get; init; }
    public string? Error { get; init; }
    public bool Success => Form != null;
}

public static class FormFileService
{
    public static string Serialize(FormDefinition form)
    {
        var file = new FormFile
        {
            Formato = FormFile.FormatName,
            VersaoEsquema = FormDefinition.CurrentSchemaVersion,
            Id = form.Id,
            Versao = form.Version,
            Autor = form.Author,
            CriadoEm = form.CreatedAt,
            ExportadoEm = DateTime.Now,
            Formulario = form
        };
        return FormJson.Serialize(file);
    }

    public static FormFileParseResult Parse(string json)
    {
        FormFile? file;
        try
        {
            file = FormJson.Deserialize<FormFile>(json);
        }
        catch (JsonException)
        {
            return Fail("O arquivo não é um questionário do MilaCollect (conteúdo inválido ou corrompido).");
        }
        catch (Exception)
        {
            return Fail("Não foi possível ler o arquivo.");
        }

        if (file is null || file.Formato != FormFile.FormatName)
            return Fail("O arquivo não é um questionário do MilaCollect.");

        if (file.VersaoEsquema > FormDefinition.CurrentSchemaVersion)
            return Fail($"Este questionário foi criado em uma versão mais nova do MilaCollect (formato {file.VersaoEsquema}). Atualize o aplicativo para importá-lo.");

        var form = file.Formulario;
        if (form is null || form.Blocks is null || form.Blocks.Count == 0)
            return Fail("O arquivo não contém perguntas.");

        form.Id = !string.IsNullOrWhiteSpace(file.Id) ? file.Id! : form.Id;
        if (string.IsNullOrWhiteSpace(form.Id))
            return Fail("O arquivo não tem identificador do questionário.");

        form.Version = file.Versao > 0 ? file.Versao : Math.Max(1, form.Version);
        form.Author = file.Autor ?? form.Author;
        form.CreatedAt = file.CriadoEm ?? form.CreatedAt;
        form.Title ??= "";
        form.Description ??= "";
        foreach (var block in form.Blocks)
        {
            block.Questions ??= new();
            foreach (var q in block.Questions) q.Options ??= new();
        }

        if (!form.AllQuestions().Any())
            return Fail("O arquivo não contém perguntas.");

        return new FormFileParseResult { Form = form };
    }

    private static FormFileParseResult Fail(string message) => new() { Error = message };

    /// <summary>Grava o .milacollect no cache e devolve o caminho (para compartilhar).</summary>
    public static async Task<string> WriteToCacheAsync(FormDefinition form)
    {
        var dir = Path.Combine(FileSystem.CacheDirectory, "compartilhar");
        Directory.CreateDirectory(dir);
        var name = (Slug.Make(form.Title, 50, '-') is { Length: > 0 } s ? s : "questionario") + $"-v{form.Version}" + FormFile.Extension;
        var path = Path.Combine(dir, name);
        await File.WriteAllTextAsync(path, Serialize(form));
        return path;
    }

    public static async Task ShareAsync(FormDefinition form)
    {
        var path = await WriteToCacheAsync(form);
        await Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = $"Questionário: {form.Title}",
            File = new ShareFile(path, "application/octet-stream")
        });
    }
}

/// <summary>Arquivos recebidos pelo "Abrir com" do Android, aguardando a tela de importação.</summary>
public static class IncomingFiles
{
    private static string? _pending;

    public static event EventHandler? Arrived;

    public static void Enqueue(string path)
    {
        _pending = path;
        Arrived?.Invoke(null, EventArgs.Empty);
    }

    public static string? Take()
    {
        var p = _pending;
        _pending = null;
        return p;
    }
}
