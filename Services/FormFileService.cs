using System.Text.Json;
using System.Text.Json.Serialization;
using MilaCollect.Models;

namespace MilaCollect.Services;

public static class FormFileService
{
    public static string Serialize(FormDefinition form) => FormFileCodec.Serialize(form);

    public static FormFileParseResult Parse(string json) => FormFileCodec.Parse(json);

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
