using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MilaCollect.Models;

namespace MilaCollect.Services;

public enum ExportFormat { Xlsx, Csv }

public class ExportOptions
{
    public ExportFormat Format { get; set; } = ExportFormat.Xlsx;
    public bool UseLabels { get; set; } = true;
    public bool IncludeDrafts { get; set; }

    /// <summary>Gera um .zip com a planilha e as pastas fotos/ e audios/ (caminhos relativos nas células).</summary>
    public bool IncludeMedia { get; set; }
}

/// <summary>Arquivo gerado (o CSV gera dois: respostas e dicionário).</summary>
public record ExportedFile(string Path, string FileName, string ContentType);

/// <summary>Exporta as respostas de uma pesquisa em planilha (XLSX) ou CSV. As regras estão em ExportCore (iguais às do site).</summary>
public static class ExportService
{
    public static async Task<List<ExportedFile>> ExportAsync(FormDefinition form, List<SavedResponse> responses, ExportOptions options)
    {
        var saved = responses.Where(r => options.IncludeDrafts || !r.IsDraft)
                             .OrderBy(r => r.CreatedAt)
                             .ToList();
        var rows = saved.Select(ToRow).ToList();
        bool xlsx = options.Format == ExportFormat.Xlsx;
        string MediaPath(ExportRow _, string file) => options.IncludeMedia ? $"{ExportCore.MediaFolder(file)}/{file}" : file;

        var columns = ExportCore.BuildColumns(form, rows, options.UseLabels, xlsx, MediaPath);
        var data = ExportCore.BuildData(columns, rows);

        var dir = Path.Combine(FileSystem.CacheDirectory, "exportar");
        if (Directory.Exists(dir))
            foreach (var old in Directory.GetFiles(dir)) TryDelete(old);
        Directory.CreateDirectory(dir);

        var baseName = ExportCore.BaseName(form, DateTime.Now);
        var files = await WriteSheetsAsync(form, saved, columns, data, options, dir, baseName);
        if (!options.IncludeMedia) return files;

        // .zip: planilha(s) na raiz + fotos/ + audios/
        var zipPath = Path.Combine(dir, baseName + ".zip");
        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach (var f in files) zip.CreateEntryFromFile(f.Path, f.FileName, CompressionLevel.Optimal);
            foreach (var r in saved)
            {
                var answers = ExportCore.ParseAnswers(r.AnswersJson);
                foreach (var name in MediaValue.ReferencedFiles(form, answers))
                {
                    var src = Path.Combine(MediaService.Root, r.Id.ToString(), name);
                    if (!File.Exists(src)) continue;
                    // Fotos e áudios já são comprimidos: guardar sem recomprimir.
                    zip.CreateEntryFromFile(src, ExportCore.MediaFolder(name) + "/" + name, CompressionLevel.NoCompression);
                }
            }
        });
        foreach (var f in files) TryDelete(f.Path);
        return new() { new ExportedFile(zipPath, baseName + ".zip", "application/zip") };
    }

    private static ExportRow ToRow(SavedResponse r) => new(
        r.Id,
        r.IsDraft ? r.UpdatedAt ?? r.CreatedAt : r.CreatedAt,
        r.RespondentName,
        r.DeviceName,
        r.IsDraft ? "rascunho" : r.Refused ? "recusou participar" : r.SyncedAt.HasValue ? "sincronizada" : "finalizada",
        r.EffectiveFormVersion,
        ExportCore.ParseAnswers(r.AnswersJson));

    private static async Task<List<ExportedFile>> WriteSheetsAsync(FormDefinition form, List<SavedResponse> rows, List<ExportCore.Column> columns,
        List<Dictionary<string, object?>> data, ExportOptions options, string dir, string baseName)
    {
        if (options.Format == ExportFormat.Xlsx)
        {
            var about = ExportCore.BuildAbout(form, rows.Count, rows.Count(r => !r.IsDraft && !r.Refused), rows.Count(r => r.Refused),
                rows.Count(r => r.IsDraft), options.UseLabels,
                options.IncludeMedia
                    ? "Nas pastas fotos/ e audios/ do .zip; as células trazem o caminho (ex.: fotos/r12_q3_1.jpg)"
                    : "Só o nome do arquivo (exporte com \"Incluir fotos e áudios\" para receber os arquivos)",
                $"MilaCollect {AppInfo.Current.VersionString}", DateTime.Now);
            var sheets = ExportCore.BuildSheets(columns, data, form, about);

            var path = Path.Combine(dir, baseName + ".xlsx");
            await Task.Run(() =>
            {
                MiniExcelLibs.MiniExcel.SaveAs(path, sheets, overwriteFile: true);
                XlsxHeaderColors.Apply(path, "Respostas", ExportCore.CollectionColumnCount(columns));
            });
            return new() { new ExportedFile(path, baseName + ".xlsx", ExportCore.XlsxContentType) };
        }
        else
        {
            var path = Path.Combine(dir, baseName + ".csv");
            var dictPath = Path.Combine(dir, baseName + "_dicionario.csv");
            await File.WriteAllTextAsync(path, ExportCore.ToCsv(columns.Select(c => c.Header).ToList(), data), new UTF8Encoding(true));
            await File.WriteAllTextAsync(dictPath, ExportCore.ToCsv(ExportCore.DictionaryColumns, ExportCore.BuildDictionary(form)),
                new UTF8Encoding(true));
            var result = new List<ExportedFile>
            {
                new ExportedFile(path, baseName + ".csv", "text/csv"),
                new ExportedFile(dictPath, baseName + "_dicionario.csv", "text/csv")
            };
            var lists = ExportCore.BuildLists(form);
            if (lists.Count > 0)
            {
                var listsPath = Path.Combine(dir, baseName + "_listas.csv");
                await File.WriteAllTextAsync(listsPath, ExportCore.ToCsv(ExportCore.ListColumns, lists), new UTF8Encoding(true));
                result.Add(new ExportedFile(listsPath, baseName + "_listas.csv", "text/csv"));
            }
            return result;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
