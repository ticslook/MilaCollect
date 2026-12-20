using System.IO.Compression;
using System.Xml.Linq;

namespace MilaCollect.Services;

/// <summary>
/// Pinta o cabeçalho da aba Respostas do XLSX gerado pelo MiniExcel (que não tem cor por coluna):
/// as primeiras colunas (dados da coleta: quem coletou, quando, aparelho…) num cinza-azulado e as demais
/// (respostas dos participantes) no verde claro do MilaCollect. Mexe só no styles.xml e na linha 1 da aba.
/// Se algo no arquivo não estiver como esperado, deixa a planilha como veio (a cor é um extra, nunca um erro).
/// </summary>
public static class XlsxHeaderColors
{
    /// <summary>Cor do cabeçalho das colunas da coleta (ARGB).</summary>
    public const string CollectionColor = "FFE3E9EF";
    /// <summary>Cor do cabeçalho das colunas de resposta (ARGB; Green100 do app).</summary>
    public const string AnswerColor = "FFDAF1DE";

    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Aplica as cores no XLSX do arquivo (gravado no lugar).</summary>
    public static void Apply(string path, string sheetName, int collectionColumns)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
            Apply(fs, sheetName, collectionColumns);
        }
        catch { /* planilha continua válida, só sem cor */ }
    }

    /// <summary>Aplica as cores no XLSX do fluxo (precisa permitir leitura, escrita e posição).</summary>
    public static void Apply(Stream xlsx, string sheetName, int collectionColumns)
    {
        try { ApplyCore(xlsx, sheetName, collectionColumns); }
        catch { /* idem */ }
    }

    private static void ApplyCore(Stream xlsx, string sheetName, int collectionColumns)
    {
        xlsx.Position = 0;
        using var zip = new ZipArchive(xlsx, ZipArchiveMode.Update, leaveOpen: true);

        var sheetPath = FindSheetPath(zip, sheetName);
        var stylesEntry = zip.GetEntry("xl/styles.xml");
        var sheetEntry = sheetPath is null ? null : zip.GetEntry(sheetPath);
        if (stylesEntry is null || sheetEntry is null) return;

        var sheet = Load(sheetEntry);
        var headerRow = sheet.Root?.Element(S + "sheetData")?.Elements(S + "row").FirstOrDefault();
        if (headerRow is null) return;
        var cells = headerRow.Elements(S + "c").ToList();
        if (cells.Count == 0) return;

        var styles = Load(stylesEntry);
        var root = styles.Root!;
        var fills = root.Element(S + "fills");
        var xfs = root.Element(S + "cellXfs");
        if (fills is null || xfs is null) return;

        int AddFill(string argb)
        {
            fills.Add(new XElement(S + "fill",
                new XElement(S + "patternFill", new XAttribute("patternType", "solid"),
                    new XElement(S + "fgColor", new XAttribute("rgb", argb)),
                    new XElement(S + "bgColor", new XAttribute("indexed", "64")))));
            var n = fills.Elements(S + "fill").Count();
            fills.SetAttributeValue("count", n);
            return n - 1;
        }

        var xfList = xfs.Elements(S + "xf").ToList();
        int AddXf(int baseIndex, int fillId)
        {
            var model = baseIndex >= 0 && baseIndex < xfList.Count ? new XElement(xfList[baseIndex]) : new XElement(S + "xf",
                new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("borderId", 0), new XAttribute("xfId", 0));
            model.SetAttributeValue("fillId", fillId);
            model.SetAttributeValue("applyFill", 1);
            xfs.Add(model);
            var n = xfs.Elements(S + "xf").Count();
            xfs.SetAttributeValue("count", n);
            return n - 1;
        }

        // Cada célula do cabeçalho ganha a cor do seu grupo, mantendo fonte, borda e alinhamento que já tinha.
        var cache = new Dictionary<(int, bool), int>();
        int collectionFill = AddFill(CollectionColor), answerFill = AddFill(AnswerColor);
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var col = ColumnIndex((string?)cell.Attribute("r")) ?? i;
            var isCollection = col < collectionColumns;
            var baseXf = int.TryParse((string?)cell.Attribute("s"), out var s) ? s : 0;
            if (!cache.TryGetValue((baseXf, isCollection), out var xf))
                cache[(baseXf, isCollection)] = xf = AddXf(baseXf, isCollection ? collectionFill : answerFill);
            cell.SetAttributeValue("s", xf);
        }

        Save(zip, stylesEntry, styles);
        Save(zip, sheetEntry, sheet);
    }

    private static string? FindSheetPath(ZipArchive zip, string sheetName)
    {
        var wbEntry = zip.GetEntry("xl/workbook.xml");
        var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (wbEntry is null || relsEntry is null) return null;
        var sheetEl = Load(wbEntry).Root?.Element(S + "sheets")?.Elements(S + "sheet")
            .FirstOrDefault(e => (string?)e.Attribute("name") == sheetName);
        var rid = (string?)sheetEl?.Attribute(R + "id");
        if (rid is null) return null;
        var target = (string?)Load(relsEntry).Root?.Elements(Rel + "Relationship")
            .FirstOrDefault(e => (string?)e.Attribute("Id") == rid)?.Attribute("Target");
        if (target is null) return null;
        target = target.TrimStart('/');
        return target.StartsWith("xl/") ? target : "xl/" + target;
    }

    /// <summary>"C1" → 2 (base zero).</summary>
    private static int? ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        int n = 0, i = 0;
        for (; i < cellRef.Length && char.IsLetter(cellRef[i]); i++) n = n * 26 + (char.ToUpperInvariant(cellRef[i]) - 'A' + 1);
        return i == 0 ? null : n - 1;
    }

    private static XDocument Load(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        return XDocument.Load(s);
    }

    private static void Save(ZipArchive zip, ZipArchiveEntry entry, XDocument doc)
    {
        var name = entry.FullName;
        entry.Delete();
        var fresh = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = fresh.Open();
        doc.Save(s, SaveOptions.DisableFormatting);
    }
}
