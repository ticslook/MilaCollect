using MilaCollect.Api.Forms;
using MilaCollect.Models;
using MilaCollect.Services;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>Título da pesquisa: obrigatório e com no máximo 110 caracteres para salvar/publicar.</summary>
public class TituloPesquisaTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Titulo_vazio_pede_um_titulo(string? titulo) =>
        Assert.Equal("Dê um título à pesquisa.", FormValidator.TitleProblem(titulo));

    [Fact]
    public void Ate_110_caracteres_passa_e_111_nao()
    {
        Assert.Null(FormValidator.TitleProblem(new string('a', 110)));
        Assert.Null(FormValidator.TitleProblem("  " + new string('a', 110) + "  "));
        Assert.Contains("111 caracteres", FormValidator.TitleProblem(new string('a', 111)));
    }

    [Fact]
    public void Publicar_recusa_titulo_longo_mas_aplicar_continua_valendo()
    {
        var def = new FormDefinition
        {
            Id = "t", Title = new string('x', 120),
            Blocks = { new FormBlock { Title = "Bloco 1", Questions = { new Question { Id = "q1", Text = "Nome", Type = QuestionType.Text } } } }
        };
        Assert.Empty(FormValidator.Validate(def));
        Assert.Contains(FormEditorService.Problems(def), p => p.Contains("máximo é 110"));
    }
}
