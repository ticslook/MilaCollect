using System.Text;
using System.Text.Json;
using MilaCollect.Models;

namespace MilaCollect.Services;

/// <summary>Uma linha de lista colada ou importada: item e, nas listas encadeadas, o item da lista mãe.</summary>
public record ListLine(string? Parent, string Label);

/// <summary>
/// Fontes de opções para a lista suspensa: texto colado (uma por linha; "mãe;item" nas encadeadas),
/// arquivos CSV/XLSX no mesmo formato e a lista pronta de estados e municípios do IBGE (Resources/Raw/lists).
/// </summary>
public static class ListSources
{
    // ===================== Texto colado e arquivos =====================

    private static readonly HashSet<string> HeaderItems = new() { "item", "itens", "opcao", "opcoes", "rotulo", "nome", "label", "municipio", "cidade", "valor" };
    private static readonly HashSet<string> HeaderParents = new() { "mae", "lista mae", "pai", "uf", "estado", "parent", "grupo" };

    /// <summary>
    /// Lê linhas "item" ou "mãe;item" (também aceita tabulação, como ao copiar do Excel).
    /// Sem lista mãe, a linha inteira é o item. Ignora linhas vazias e um cabeçalho óbvio na primeira linha.
    /// </summary>
    public static List<ListLine> ParseText(string? text, bool chained)
    {
        var rows = new List<string[]>();
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (!chained)
            {
                rows.Add(new[] { line });
                continue;
            }
            int cut = line.IndexOf('\t');
            if (cut < 0) cut = line.IndexOf(';');
            rows.Add(cut < 0 ? new[] { "", line } : new[] { line[..cut], line[(cut + 1)..] });
        }
        return FromRows(rows, chained);
    }

    /// <summary>Linhas de uma planilha ou CSV: coluna A = item (ou A = mãe e B = item, nas encadeadas).</summary>
    public static List<ListLine> FromRows(IEnumerable<string[]> rows, bool chained)
    {
        var list = new List<ListLine>();
        bool first = true;
        foreach (var cells in rows)
        {
            var c = cells.Select(x => (x ?? "").Trim().Trim('"').Trim()).ToArray();
            string? parent = null;
            string label;
            if (chained && c.Length >= 2)
            {
                parent = c[0];
                label = c[1];
            }
            else
            {
                label = c.FirstOrDefault(x => x.Length > 0) ?? "";
            }
            if (label.Length == 0) continue;

            if (first)
            {
                first = false;
                bool header = HeaderItems.Contains(Slug.Fold(label))
                              && (!chained || parent is null || HeaderParents.Contains(Slug.Fold(parent)));
                if (header) continue;
            }
            list.Add(new ListLine(string.IsNullOrWhiteSpace(parent) ? null : parent, label));
        }
        return list;
    }

    /// <summary>Lê um arquivo .csv, .txt ou .xlsx escolhido pelo usuário.</summary>
    public static async Task<List<ListLine>> ReadFileAsync(FileResult file, bool chained)
    {
        var ext = System.IO.Path.GetExtension(file.FileName).ToLowerInvariant();
        await using var stream = await file.OpenReadAsync();
        if (ext is ".xlsx" or ".xlsm")
        {
            // MiniExcel precisa de um stream com Seek: copia para a memória.
            var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            var rows = await Task.Run(() =>
            {
                var result = new List<string[]>();
                foreach (IDictionary<string, object?> row in MiniExcelLibs.MiniExcel.Query(ms, useHeaderRow: false))
                    result.Add(row.OrderBy(kv => ColumnIndex(kv.Key)).Select(kv => Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray());
                return result;
            });
            return FromRows(rows, chained);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = await reader.ReadToEndAsync();
        if (!chained) return ParseText(text, false);

        // CSV com ";" ou "," (ou tabulação): primeira coluna = mãe, segunda = item.
        char sep = text.Contains('\t') ? '\t' : text.Contains(';') ? ';' : ',';
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => SplitCsv(l, sep)).ToList();
        return FromRows(lines, true);
    }

    private static int ColumnIndex(string key)
    {
        int n = 0;
        foreach (var ch in key.ToUpperInvariant())
            if (ch is >= 'A' and <= 'Z') n = n * 26 + (ch - 'A' + 1);
        return n;
    }

    private static string[] SplitCsv(string line, char sep)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (ch == sep && !quoted) { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        cells.Add(sb.ToString());
        return cells.ToArray();
    }

    /// <summary>
    /// Transforma as linhas em opções novas (código gerado do texto, único na lista).
    /// Nas encadeadas, a mãe é procurada pelo texto (sem acento/maiúsculas) ou pelo código da lista mãe.
    /// Devolve as opções e quantas linhas tinham mãe desconhecida (essas ficam de fora).
    /// </summary>
    public static (List<QuestionOption> Added, int UnknownParent, int Repeated) ToOptions(
        IEnumerable<ListLine> lines, List<QuestionOption> existing, Question? parentQuestion)
    {
        var used = existing.Select(o => o.Value).ToHashSet();
        var seen = existing.Select(o => Key(o.Parent, o.Label)).ToHashSet();
        Dictionary<string, string>? parentByText = null;
        if (parentQuestion != null)
        {
            parentByText = new();
            foreach (var p in parentQuestion.Options)
            {
                parentByText.TryAdd(Slug.Fold(p.Label), p.Value);
                parentByText.TryAdd(Slug.Fold(p.Value), p.Value);
            }
            // Lista mãe com os estados do IBGE: aceita também a sigla (RO;Porto Velho).
            if (_ibge is { } ibge)
                foreach (var uf in ibge.Ufs)
                    if (parentQuestion.Options.Any(p => p.Value == uf.Code))
                        parentByText.TryAdd(Slug.Fold(uf.Sigla), uf.Code);
        }

        var added = new List<QuestionOption>();
        int unknown = 0, repeated = 0;
        foreach (var line in lines)
        {
            string? parent = null;
            if (parentByText != null)
            {
                if (line.Parent is null || !parentByText.TryGetValue(Slug.Fold(line.Parent), out parent))
                {
                    unknown++;
                    continue;
                }
            }
            if (!seen.Add(Key(parent, line.Label)))
            {
                repeated++;
                continue;
            }
            var baseCode = Slug.Make(line.Label, 30);
            if (baseCode.Length == 0) baseCode = $"op{existing.Count + added.Count + 1}";
            var code = Slug.Unique(baseCode, used);
            used.Add(code);
            added.Add(new QuestionOption { Value = code, Label = line.Label, Parent = parent });
        }
        return (added, unknown, repeated);
    }

    private static string Key(string? parent, string label) => (parent ?? "") + "\u0001" + Slug.Fold(label.Trim());

    // ===================== Lista pronta: IBGE =====================

    public record Uf(string Code, string Sigla, string Name);
    public record Municipio(string Code, string Name, string UfCode);

    private static (List<Uf> Ufs, List<Municipio> Municipios)? _ibge;

    /// <summary>Estados (27) e municípios (5.570+) do IBGE, embutidos no app (Resources/Raw/lists/ibge_municipios.json).</summary>
    public static async Task<(List<Uf> Ufs, List<Municipio> Municipios)> LoadIbgeAsync()
    {
        if (_ibge is { } cached) return cached;
        await using var stream = await FileSystem.OpenAppPackageFileAsync("lists/ibge_municipios.json");
        using var doc = await JsonDocument.ParseAsync(stream);
        var ufs = doc.RootElement.GetProperty("ufs").EnumerateArray()
            .Select(a => new Uf(a[0].GetInt32().ToString(), a[1].GetString()!, a[2].GetString()!)).ToList();
        var mun = doc.RootElement.GetProperty("municipios").EnumerateArray()
            .Select(a => new Municipio(a[0].GetInt32().ToString(), a[1].GetString()!, a[2].GetInt32().ToString())).ToList();
        var result = (ufs, mun);
        _ibge = result;
        return result;
    }
}
