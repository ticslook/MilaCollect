using MilaCollect.Services;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>As pesquisas que vão dentro do app (Resources/Raw/forms) precisam abrir e estar prontas para aplicar.</summary>
public class PesquisaEmbutidaTests
{
    private static string PastaForms()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MilaCollect.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "Resources", "Raw", "forms");
    }

    [Fact]
    public void So_a_pesquisa_de_exemplo_vai_no_app_e_ela_e_valida()
    {
        var arquivos = Directory.GetFiles(PastaForms(), "*.milacollect");
        Assert.Equal(new[] { "exemplo-milacollect.milacollect" }, arquivos.Select(Path.GetFileName).ToArray());

        var r = FormFileCodec.Parse(File.ReadAllText(arquivos[0]));
        Assert.True(r.Success, r.Error);
        Assert.Equal("exemplo-milacollect", r.Form!.Id);
        Assert.Empty(FormValidator.Validate(r.Form));
    }
}
