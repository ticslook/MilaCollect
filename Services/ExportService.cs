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

/// <summary>Exporta as respostas de uma pesquisa em planilha (XLSX) ou CSV.</summary>
public static class ExportService
{
    private static readonly CultureInfo PtBr = new("pt-BR");

    private record Column(string Header, Func<SavedResponse, Dictionary<string, string>, object?> Value);

    public static async Task<List<ExportedFile>> ExportAsync(FormDefinition form, List<SavedResponse> responses, ExportOptions options)
    {
        var rows = responses.Where(r => options.IncludeDrafts || !r.IsDraft)
                            .OrderBy(r => r.CreatedAt)
                            .ToList();

        var columns = BuildColumns(form, rows, options);
        var data = rows.Select(r =>
        {
            var answers = ParseAnswers(r.AnswersJson);
            var row = new Dictionary<string, object?>();
            foreach (var c in columns) row[c.Header] = c.Value(r, answers);
            return row;
        }).ToList();

        var dictionary = BuildDictionary(form);

        var dir = Path.Combine(FileSystem.CacheDirectory, "exportar");
        if (Directory.Exists(dir))
            foreach (var old in Directory.GetFiles(dir)) TryDelete(old);
        Directory.CreateDirectory(dir);

        var baseName = (Slug.Make(form.Title, 40, '-') is { Length: > 0 } s ? s : "pesquisa") + $"_{DateTime.Now:yyyyMMdd-HHmm}";

        var files = await WriteSheetsAsync(form, rows, columns, data, dictionary, options, dir, baseName);
        if (!options.IncludeMedia) return files;

        // .zip: planilha(s) na raiz + fotos/ + audios/
        var zipPath = Path.Combine(dir, baseName + ".zip");
        await Task.Run(() =>
        {
            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach (var f in files) zip.CreateEntryFromFile(f.Path, f.FileName, CompressionLevel.Optimal);
            foreach (var r in rows)
            {
                var answers = ParseAnswers(r.AnswersJson);
                foreach (var name in MediaValue.ReferencedFiles(form, answers))
                {
                    var src = Path.Combine(MediaService.Root, r.Id.ToString(), name);
                    if (!File.Exists(src)) continue;
                    // Fotos e áudios já são comprimidos: guardar sem recomprimir.
                    zip.CreateEntryFromFile(src, MediaFolder(name) + "/" + name, CompressionLevel.NoCompression);
                }
            }
        });
        foreach (var f in files) TryDelete(f.Path);
        return new() { new ExportedFile(zipPath, baseName + ".zip", "application/zip") };
    }

    private static string MediaFolder(string file) => file.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) ? "audios" : "fotos";

    private static async Task<List<ExportedFile>> WriteSheetsAsync(FormDefinition form, List<SavedResponse> rows, List<Column> columns,
        List<Dictionary<string, object?>> data, List<Dictionary<string, object?>> dictionary, ExportOptions options, string dir, string baseName)
    {
        if (options.Format == ExportFormat.Xlsx)
        {
            var about = new List<Dictionary<string, object?>>
            {
                new() { ["Campo"] = "Pesquisa", ["Valor"] = form.Title },
                new() { ["Campo"] = "Versão do questionário", ["Valor"] = form.Version },
                new() { ["Campo"] = "Autor", ["Valor"] = form.Author ?? "" },
                new() { ["Campo"] = "Data da exportação", ["Valor"] = DateTime.Now.ToString("dd/MM/yyyy HH:mm") },
                new() { ["Campo"] = "Total de respostas", ["Valor"] = rows.Count },
                new() { ["Campo"] = "Finalizadas", ["Valor"] = rows.Count(r => !r.IsDraft && !r.Refused) },
                new() { ["Campo"] = "Recusaram participar", ["Valor"] = rows.Count(r => r.Refused) },
                new() { ["Campo"] = "Em andamento (rascunhos)", ["Valor"] = rows.Count(r => r.IsDraft) },
                new() { ["Campo"] = "Valores", ["Valor"] = options.UseLabels ? "Rótulos (texto das opções)" : "Códigos das opções" },
                new() { ["Campo"] = "Múltipla escolha", ["Valor"] = "Uma coluna por opção (codigo__opcao): 1 = marcou, 0 = não marcou" },
                new() { ["Campo"] = "Grades", ["Valor"] = "Múltipla escolha: uma coluna por linha (codigo__linha). Caixas: uma coluna por linha e coluna (codigo__linha__coluna) com 1/0" },
                new() { ["Campo"] = "Gerado por", ["Valor"] = $"MilaCollect {AppInfo.Current.VersionString}" },
            };
            if (form.HasMediaFiles)
                about.Insert(about.Count - 1, new() { ["Campo"] = "Fotos e áudios", ["Valor"] = options.IncludeMedia
                    ? "Nas pastas fotos/ e audios/ do .zip; as células trazem o caminho (ex.: fotos/r12_q3_1.jpg)"
                    : "Só o nome do arquivo (exporte com \"Incluir fotos e áudios\" para receber os arquivos)" });
            if (form.AllQuestions().Any(q => q.Type == QuestionType.Location) || form.RecordLocation)
                about.Insert(about.Count - 1, new() { ["Campo"] = "Localização", ["Valor"] = "Latitude e longitude em graus decimais (WGS84); precisão em metros" });

            // Sem linhas, o MiniExcel não sabe os cabeçalhos: grava uma linha vazia com as colunas.
            object respostas = data.Count > 0
                ? data
                : new List<Dictionary<string, object?>> { columns.ToDictionary(c => c.Header, _ => (object?)null) };

            var sheets = new Dictionary<string, object>
            {
                ["Respostas"] = respostas,
                ["Dicionário"] = dictionary,
            };
            var lists = BuildLists(form);
            if (lists.Count > 0) sheets["Listas"] = lists;
            sheets["Sobre"] = about;

            var path = Path.Combine(dir, baseName + ".xlsx");
            await Task.Run(() => MiniExcelLibs.MiniExcel.SaveAs(path, sheets, overwriteFile: true));
            return new() { new ExportedFile(path, baseName + ".xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet") };
        }
        else
        {
            var path = Path.Combine(dir, baseName + ".csv");
            var dictPath = Path.Combine(dir, baseName + "_dicionario.csv");
            await File.WriteAllTextAsync(path, ToCsv(columns.Select(c => c.Header).ToList(), data), new UTF8Encoding(true));
            await File.WriteAllTextAsync(dictPath,
                ToCsv(new List<string> { "nº", "codigo", "texto", "tipo", "obrigatoria", "bloco", "condicao", "opcoes", "regras" }, dictionary),
                new UTF8Encoding(true));
            var result = new List<ExportedFile>
            {
                new ExportedFile(path, baseName + ".csv", "text/csv"),
                new ExportedFile(dictPath, baseName + "_dicionario.csv", "text/csv")
            };
            var lists = BuildLists(form);
            if (lists.Count > 0)
            {
                var listsPath = Path.Combine(dir, baseName + "_listas.csv");
                await File.WriteAllTextAsync(listsPath, ToCsv(ListColumns, lists), new UTF8Encoding(true));
                result.Add(new ExportedFile(listsPath, baseName + "_listas.csv", "text/csv"));
            }
            return result;
        }
    }

    // ===================== Listas longas =====================

    /// <summary>Listas suspensas com mais opções que isto vão para a aba "Listas" (o Dicionário só resume).</summary>
    private const int LongListThreshold = 50;

    private static readonly List<string> ListColumns = new() { "pergunta", "codigo", "rotulo", "codigo_mae", "rotulo_mae" };

    private static bool IsLongList(Question q) => q.Type == QuestionType.Dropdown && q.Options.Count > LongListThreshold;

    /// <summary>Todas as opções das listas longas (ex.: municípios do IBGE), com a lista mãe nas encadeadas.</summary>
    private static List<Dictionary<string, object?>> BuildLists(FormDefinition form)
    {
        var all = form.AllQuestions().ToList();
        var rows = new List<Dictionary<string, object?>>();
        foreach (var q in all.Where(IsLongList))
        {
            var parent = q.IsChainedList ? all.FirstOrDefault(x => x.Id == q.ListParentId) : null;
            var parentLabels = parent?.Options.GroupBy(o => o.Value).ToDictionary(g => g.Key, g => g.First().Label);
            foreach (var o in q.Options)
                rows.Add(new()
                {
                    ["pergunta"] = q.Id,
                    ["codigo"] = o.Value,
                    ["rotulo"] = o.Label,
                    ["codigo_mae"] = o.Parent ?? "",
                    ["rotulo_mae"] = o.Parent != null && parentLabels != null && parentLabels.TryGetValue(o.Parent, out var pl) ? pl : ""
                });
        }
        return rows;
    }

    // ===================== Colunas =====================

    private static List<Column> BuildColumns(FormDefinition form, List<SavedResponse> rows, ExportOptions options)
    {
        var columns = new List<Column>
        {
            new("id_resposta", (r, _) => r.Id),
            new("coletado_em", (r, _) => (r.IsDraft ? r.UpdatedAt ?? r.CreatedAt : r.CreatedAt).ToString("yyyy-MM-dd HH:mm")),
            new("entrevistador", (r, _) => string.IsNullOrWhiteSpace(r.RespondentName) ? "Visitante" : r.RespondentName),
            new("aparelho", (r, _) => r.DeviceName ?? ""),
            new("status", (r, _) => r.IsDraft ? "rascunho" : r.Refused ? "recusou participar" : r.SyncedAt.HasValue ? "sincronizada" : "finalizada"),
            new("versao_questionario", (r, _) => r.EffectiveFormVersion),
        };

        bool xlsx = options.Format == ExportFormat.Xlsx;
        var known = new HashSet<string> { FormDefinition.InterviewLocationKey, FormDefinition.InterviewAudioKey };
        string MediaPath(string file) => options.IncludeMedia ? $"{MediaFolder(file)}/{file}" : file;

        // Localização e gravação da entrevista: logo depois das colunas fixas.
        bool anyKey(string key) => rows.Any(r => ParseAnswers(r.AnswersJson).ContainsKey(key));
        if (form.RecordLocation || anyKey(FormDefinition.InterviewLocationKey))
            AddLocationColumns(columns, "loc_entrevista", FormDefinition.InterviewLocationKey, xlsx);
        if (form.RecordInterviewAudio || anyKey(FormDefinition.InterviewAudioKey))
            AddAudioColumns(columns, "audio_entrevista", FormDefinition.InterviewAudioKey, xlsx, MediaPath);

        foreach (var q in form.AllQuestions())
        {
            known.Add(q.Id);
            known.Add(q.AudioKey);
            var question = q;

            if (q.Type == QuestionType.Photo)
            {
                int max = Math.Max(q.EffectiveMaxPhotos, rows.Select(r => MediaValue.Photos(ParseAnswers(r.AnswersJson).GetValueOrDefault(q.Id)).Count).DefaultIfEmpty(0).Max());
                for (int i = 0; i < max; i++)
                {
                    int index = i;
                    columns.Add(new(max == 1 ? q.Id : $"{q.Id}_{i + 1}", (_, a) =>
                    {
                        var files = MediaValue.Photos(a.GetValueOrDefault(question.Id));
                        return index < files.Count ? MediaPath(files[index]) : null;
                    }));
                }
            }
            else if (q.Type == QuestionType.Location)
            {
                AddLocationColumns(columns, q.Id, q.Id, xlsx);
            }
            else if (q.Type == QuestionType.Audio)
            {
                AddAudioColumns(columns, q.Id, q.Id, xlsx, MediaPath);
            }
            else if (q.Type == QuestionType.MultiChoice)
            {
                foreach (var opt in q.ChoiceOptions())
                {
                    var option = opt;
                    columns.Add(new($"{q.Id}__{opt.Value}", (_, a) =>
                    {
                        // Pergunta não respondida/oculta: vazio. Respondida: 1 ou 0.
                        if (!a.TryGetValue(question.Id, out var v) || string.IsNullOrEmpty(v)) return null;
                        var marked = v.Split(';', StringSplitOptions.RemoveEmptyEntries).Contains(option.Value);
                        return xlsx ? (object)(marked ? 1 : 0) : (marked ? "1" : "0");
                    }));
                }
            }
            else if (q.Type == QuestionType.ChoiceGrid)
            {
                foreach (var row in q.GridRows())
                {
                    var r = row;
                    columns.Add(new($"{q.Id}__{r.Value}", (_, a) =>
                    {
                        if (!a.TryGetValue(question.Id, out var v) || string.IsNullOrEmpty(v)) return null;
                        var col = Question.ParseGrid(v).GetValueOrDefault(r.Value)?.FirstOrDefault();
                        if (col is null) return null;
                        return options.UseLabels ? question.ColumnLabel(col) : col;
                    }));
                }
            }
            else if (q.Type == QuestionType.CheckboxGrid)
            {
                foreach (var row in q.GridRows())
                    foreach (var colOpt in q.Options)
                    {
                        var r = row; var col = colOpt;
                        columns.Add(new($"{q.Id}__{r.Value}__{col.Value}", (_, a) =>
                        {
                            if (!a.TryGetValue(question.Id, out var v) || string.IsNullOrEmpty(v)) return null;
                            var marked = Question.ParseGrid(v).GetValueOrDefault(r.Value)?.Contains(col.Value) == true;
                            return xlsx ? (object)(marked ? 1 : 0) : (marked ? "1" : "0");
                        }));
                    }
            }
            else
            {
                columns.Add(new(q.Id, (_, a) =>
                {
                    if (!a.TryGetValue(question.Id, out var v) || string.IsNullOrEmpty(v)) return null;
                    return FormatValue(question, v, options.UseLabels, xlsx);
                }));
            }

            // Termo: data e hora do aceite (ou da recusa).
            if (q.Type == QuestionType.Consent)
            {
                var key = q.ConsentAtKey;
                known.Add(key);
                columns.Add(new($"{q.Id}_em", (_, a) => a.TryGetValue(key, out var v) && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d.ToString("yyyy-MM-dd HH:mm:ss") : null));
            }

            // Texto digitado em "Outro": coluna própria logo depois da pergunta.
            if (q.HasOther)
            {
                var key = q.OtherKey;
                known.Add(key);
                columns.Add(new(key, (_, a) => a.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null));
            }

            // "Gravar áudio da resposta": {id}_audio e {id}_audio_duracao_s.
            if (q.HasAnswerAudio || rows.Any(r => ParseAnswers(r.AnswersJson).ContainsKey(q.AudioKey)))
                AddAudioColumns(columns, $"{q.Id}_audio", q.AudioKey, xlsx, MediaPath);
        }

        // Respostas de perguntas que não existem mais nesta versão: colunas extras no fim.
        var extras = rows.SelectMany(r => ParseAnswers(r.AnswersJson).Keys)
                         .Where(k => !known.Contains(k) && !k.StartsWith('_'))
                         .Distinct()
                         .OrderBy(k => k);
        foreach (var key in extras)
        {
            var k = key;
            columns.Add(new(k, (_, a) => a.TryGetValue(k, out var v) && !string.IsNullOrEmpty(v) ? v : null));
        }

        return columns;
    }

    /// <summary>{prefixo}_lat, _lon, _precisao_m, _capturado_em (CSV com ponto decimal).</summary>
    private static void AddLocationColumns(List<Column> columns, string prefix, string key, bool xlsx)
    {
        MediaValue.LocationValue? Loc(Dictionary<string, string> a) => MediaValue.ParseLocation(a.GetValueOrDefault(key));
        columns.Add(new($"{prefix}_lat", (_, a) => Loc(a) is { } l ? (xlsx ? Math.Round(l.Latitude, 7) : l.Lat) : null));
        columns.Add(new($"{prefix}_lon", (_, a) => Loc(a) is { } l ? (xlsx ? Math.Round(l.Longitude, 7) : l.Lon) : null));
        columns.Add(new($"{prefix}_precisao_m", (_, a) => Loc(a) is { Accuracy: double acc } ? (xlsx ? Math.Round(acc, 1) : acc.ToString("0.#", CultureInfo.InvariantCulture)) : null));
        columns.Add(new($"{prefix}_capturado_em", (_, a) => Loc(a) is { } l && l.CapturedAt != DateTime.MinValue ? l.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss") : null));
    }

    /// <summary>{prefixo} (caminho do .m4a) e {prefixo}_duracao_s.</summary>
    private static void AddAudioColumns(List<Column> columns, string prefix, string key, bool xlsx, Func<string, string> path)
    {
        columns.Add(new(prefix, (_, a) => MediaValue.ParseAudio(a.GetValueOrDefault(key)) is { } au ? path(au.File) : null));
        columns.Add(new($"{prefix}_duracao_s", (_, a) => MediaValue.ParseAudio(a.GetValueOrDefault(key)) is { } au ? (xlsx ? au.Seconds : au.Seconds.ToString()) : null));
    }

    private static object? FormatValue(Question q, string value, bool labels, bool xlsx)
    {
        switch (q.Type)
        {
            case QuestionType.Number:
            case QuestionType.Likert:
            case QuestionType.Rating:
                if (xlsx && double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                    return n;
                return value;
            case QuestionType.Date:
                return labels ? q.LabelFor(value) : value;
            case QuestionType.SingleChoice:
            case QuestionType.YesNo:
            case QuestionType.Consent:
            case QuestionType.Dropdown:
                return labels ? q.LabelFor(value) : value;
            default:
                return value;
        }
    }

    private static List<Dictionary<string, object?>> BuildDictionary(FormDefinition form)
    {
        var list = new List<Dictionary<string, object?>>();
        var numbers = form.QuestionNumbers();
        int blockIndex = 0;
        foreach (var block in form.Blocks)
        {
            blockIndex++;
            var blockName = string.IsNullOrWhiteSpace(block.Title) ? $"Bloco {blockIndex}" : block.Title;
            foreach (var q in block.Questions)
            {
                string condition = "";
                if (!string.IsNullOrEmpty(q.DependsOnQuestionId))
                {
                    condition = q.DependsOnEquals != null
                        ? $"{q.DependsOnQuestionId} = {q.DependsOnEquals}"
                        : q.DependsOnNotEquals != null
                            ? $"{q.DependsOnQuestionId} diferente de {q.DependsOnNotEquals}"
                            : $"{q.DependsOnQuestionId} respondida";
                }

                var options = q.Type == QuestionType.MultiChoice
                    ? string.Join(" | ", q.ChoiceOptions().Select(o => $"{q.Id}__{o.Value} = {o.Label} (1/0)"))
                    : IsLongList(q)
                        ? $"{q.Options.Count} opções (lista completa na aba Listas ou no arquivo _listas.csv)"
                        : string.Join(" | ", q.ValueOptions().Select(o => $"{o.Value} = {o.Label}"));
                switch (q.Type)
                {
                    case QuestionType.Date: options = "data no formato aaaa-mm-dd (dd/mm/aaaa com rótulos)"; break;
                    case QuestionType.Time: options = "horário no formato hh:mm"; break;
                    case QuestionType.Rating: options = $"1 a {q.EffectiveRatingMax} ({q.RatingIconPlural})"; break;
                    case QuestionType.ChoiceGrid:
                        options = "linhas: " + string.Join(" | ", q.GridRows().Select(r => $"{q.Id}__{r.Value} = {r.Label}"))
                                + " ; colunas: " + string.Join(" | ", q.Options.Select(o => $"{o.Value} = {o.Label}"));
                        break;
                    case QuestionType.CheckboxGrid:
                        options = string.Join(" | ", q.GridRows().SelectMany(r => q.Options.Select(o =>
                            $"{q.Id}__{r.Value}__{o.Value} = {r.Label} / {o.Label} (1/0)")));
                        break;
                    case QuestionType.Photo:
                        options = q.EffectiveMaxPhotos == 1
                            ? "arquivo .jpg (pasta fotos/)"
                            : $"{q.Id}_1 … {q.Id}_{q.EffectiveMaxPhotos} = arquivos .jpg (pasta fotos/)";
                        break;
                    case QuestionType.Location:
                        options = $"{q.Id}_lat, {q.Id}_lon = graus decimais; {q.Id}_precisao_m = metros; {q.Id}_capturado_em = data e hora";
                        break;
                    case QuestionType.Audio:
                        options = $"{q.Id} = arquivo .m4a (pasta audios/); {q.Id}_duracao_s = duração em segundos";
                        break;
                    case QuestionType.Consent:
                        options = $"sim = Concordou | nao = Não concordou; {q.Id}_em = data e hora do aceite ou da recusa";
                        break;
                }

                list.Add(new()
                {
                    ["nº"] = numbers.TryGetValue(q.Id, out var num) ? (object)num : "",
                    ["codigo"] = q.Id,
                    ["texto"] = q.Text,
                    ["tipo"] = Question.TypeLabel(q.Type),
                    ["obrigatoria"] = q.Required ? "sim" : "não",
                    ["bloco"] = blockName,
                    ["condicao"] = condition,
                    ["opcoes"] = options,
                    ["regras"] = q.RulesSummary()
                });

                if (q.HasAnswerAudio)
                    list.Add(new()
                    {
                        ["nº"] = "",
                        ["codigo"] = $"{q.Id}_audio",
                        ["texto"] = $"{q.Text} — áudio da resposta",
                        ["tipo"] = "Áudio",
                        ["obrigatoria"] = "não",
                        ["bloco"] = blockName,
                        ["condicao"] = condition,
                        ["opcoes"] = $"{q.Id}_audio = arquivo .m4a (pasta audios/); {q.Id}_audio_duracao_s = duração em segundos",
                        ["regras"] = $"até {q.EffectiveMaxAudioMinutes} min"
                    });

                if (q.HasOther)
                    list.Add(new()
                    {
                        ["nº"] = "",
                        ["codigo"] = q.OtherKey,
                        ["texto"] = $"{q.Text} — {q.EffectiveOtherLabel} (especificar)",
                        ["tipo"] = "Resposta curta (texto do \"Outro\")",
                        ["obrigatoria"] = "não",
                        ["bloco"] = blockName,
                        ["condicao"] = $"{q.Id} = {q.EffectiveOtherValue}",
                        ["opcoes"] = "",
                        ["regras"] = ""
                    });
            }
        }

        if (form.RecordLocation)
            list.Insert(0, new()
            {
                ["nº"] = "", ["codigo"] = "loc_entrevista", ["texto"] = "Localização da entrevista (registrada ao abrir o questionário)",
                ["tipo"] = "Localização GPS", ["obrigatoria"] = "não", ["bloco"] = "", ["condicao"] = "",
                ["opcoes"] = "loc_entrevista_lat, loc_entrevista_lon = graus decimais; loc_entrevista_precisao_m = metros; loc_entrevista_capturado_em = data e hora",
                ["regras"] = ""
            });
        if (form.RecordInterviewAudio)
            list.Insert(form.RecordLocation ? 1 : 0, new()
            {
                ["nº"] = "", ["codigo"] = "audio_entrevista", ["texto"] = "Gravação da entrevista inteira",
                ["tipo"] = "Áudio", ["obrigatoria"] = "não", ["bloco"] = "", ["condicao"] = "",
                ["opcoes"] = "audio_entrevista = arquivo .m4a (pasta audios/); audio_entrevista_duracao_s = duração em segundos",
                ["regras"] = $"até {form.EffectiveInterviewAudioMaxMinutes} min"
            });
        return list;
    }

    // ===================== CSV =====================

    private static string ToCsv(List<string> headers, List<Dictionary<string, object?>> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', headers.Select(Escape)));
        foreach (var row in rows)
            sb.AppendLine(string.Join(';', headers.Select(h => Escape(Format(row.GetValueOrDefault(h))))));
        return sb.ToString();
    }

    private static string Format(object? value) => value switch
    {
        null => "",
        double d => d.ToString(PtBr),
        IFormattable f => f.ToString(null, PtBr),
        _ => value.ToString() ?? ""
    };

    private static string Escape(string value)
    {
        if (value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // ===================== Utilitários =====================

    private static Dictionary<string, string> ParseAnswers(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        }
        catch
        {
            return new();
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
