using System.IO.Compression;
using System.Xml.Linq;
using MilaCollect.Models;
using MilaCollect.Services;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>Cabeçalho da aba Respostas em duas cores (coleta x respostas) e coluna "grupo" no Dicionário.</summary>
public class CoresPlanilhaTests
{
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static FormDefinition Form() => new()
    {
        Id = "t", Title = "Teste", RecordLocation = true,
        Blocks = { new FormBlock { Title = "Bloco 1", Questions = {
            new Question { Id = "q1_nome", Text = "Nome", Type = QuestionType.Text },
            new Question { Id = "q2_idade", Text = "Idade", Type = QuestionType.Number } } } }
    };

    [Fact]
    public async Task Xlsx_pinta_cabecalho_da_coleta_e_das_respostas()
    {
        var form = Form();
        var rows = new List<ExportRow> { new(1, new DateTime(2026, 12, 3, 9, 41, 0), "Ana", "Tablet 1", "finalizada", 1,
            new() { ["q1_nome"] = "João", ["q2_idade"] = "47" }) };
        var columns = ExportCore.BuildColumns(form, rows, true, true, (_, f) => f);
        var collection = ExportCore.CollectionColumnCount(columns);
        Assert.Equal(6 + 4, collection); // fixas + loc_entrevista_lat/lon/precisao/capturado_em
        Assert.Equal("q1_nome", columns[collection].Header);

        var sheets = ExportCore.BuildSheets(columns, ExportCore.BuildData(columns, rows), form,
            ExportCore.BuildAbout(form, 1, 1, 0, 0, true, null, "teste", DateTime.Now));
        using var ms = new MemoryStream();
        await MiniExcelLibs.MiniExcel.SaveAsAsync(ms, sheets, excelType: MiniExcelLibs.ExcelType.XLSX);
        XlsxHeaderColors.Apply(ms, "Respostas", collection);

        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        XDocument Load(string name) { using var s = zip.GetEntry(name)!.Open(); return XDocument.Load(s); }
        var styles = Load("xl/styles.xml").Root!;
        var fills = styles.Element(S + "fills")!.Elements(S + "fill").ToList();
        var xfs = styles.Element(S + "cellXfs")!.Elements(S + "xf").ToList();
        string Color(XElement cell)
        {
            var xf = xfs[int.Parse((string)cell.Attribute("s")!)];
            var fill = fills[int.Parse((string)xf.Attribute("fillId")!)];
            return (string?)fill.Descendants(S + "fgColor").FirstOrDefault()?.Attribute("rgb") ?? "";
        }
        var header = Load("xl/worksheets/sheet1.xml").Descendants(S + "row").First().Elements(S + "c").ToList();
        Assert.Equal(columns.Count, header.Count);
        Assert.All(header.Take(collection), c => Assert.Equal(XlsxHeaderColors.CollectionColor, Color(c)));
        Assert.All(header.Skip(collection), c => Assert.Equal(XlsxHeaderColors.AnswerColor, Color(c)));

        // Ainda abre normalmente.
        ms.Position = 0;
        var lidas = MiniExcelLibs.MiniExcel.Query(ms, useHeaderRow: true, sheetName: "Respostas").ToList();
        Assert.Single(lidas);
    }

    [Fact]
    public void Dicionario_traz_o_grupo_de_cada_variavel()
    {
        var dic = ExportCore.BuildDictionary(Form());
        Assert.Equal("id_resposta", dic[0]["codigo"]);
        Assert.All(dic.Take(6), d => Assert.Equal("Coleta", d["grupo"]));
        Assert.Equal("Coleta", dic.Single(d => (string?)d["codigo"] == "loc_entrevista")["grupo"]);
        Assert.Equal("Resposta", dic.Single(d => (string?)d["codigo"] == "q1_nome")["grupo"]);
        Assert.Contains("grupo", ExportCore.DictionaryColumns);
    }
}
