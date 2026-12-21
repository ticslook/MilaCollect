using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MilaCollect.Api.Admin;
using MilaCollect.Api.Data;
using MilaCollect.Shared;
using Xunit;

namespace MilaCollect.Web.Tests;

public class AdministracaoTests
{
    private static IConfiguration Config(string? emails) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [AdminService.ConfigKey] = emails }).Build();

    [Theory]
    [InlineData("admin@exemplo.test", "admin@exemplo.test", true)]
    [InlineData("outro@exemplo.test; ADMIN@Exemplo.test", "admin@exemplo.test", true)]
    [InlineData("a@exemplo.test, b@exemplo.test", "b@exemplo.test", true)]
    [InlineData("admin@exemplo.test", "intruso@exemplo.test", false)]
    [InlineData("", "admin@exemplo.test", false)]
    [InlineData(null, "admin@exemplo.test", false)]
    [InlineData("admin@exemplo.test", "", false)]
    public void So_os_emails_de_Admin_Emails_sao_administradores(string? lista, string email, bool esperado) =>
        Assert.Equal(esperado, AdminService.IsAdmin(email, Config(lista)));

    [Fact]
    public async Task Visao_geral_conta_usuarios_pesquisas_respostas_e_lixeira()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var ana = new User { Name = "Ana", Email = "ana@exemplo.test", CreatedAt = DateTime.UtcNow.AddDays(-20) };
        var bia = new User { Name = "Bia", Email = "bia@exemplo.test" };
        db.Users.AddRange(ana, bia);
        var ativa = new Form { OwnerId = ana.Id, Title = "Ativa", Code = "AAA-01", Visibility = FormVisibility.Public };
        var apagada = new Form { OwnerId = ana.Id, Title = "Apagada", Code = "BBB-02", DeletedAt = DateTime.UtcNow };
        db.Forms.AddRange(ativa, apagada);
        db.FormMembers.Add(new FormMember { FormId = ativa.Id, UserId = bia.Id, Role = FormRole.Interviewer });
        db.PublicLinks.Add(new PublicLink { FormId = ativa.Id, Slug = "evento" });
        for (int i = 0; i < 3; i++)
            db.Responses.Add(new Response { FormId = ativa.Id, ResponseUid = Guid.NewGuid(), Source = i == 0 ? ResponseSource.Link : ResponseSource.App });
        db.Responses.Add(new Response { FormId = apagada.Id, ResponseUid = Guid.NewGuid(), Refused = true });
        await db.SaveChangesAsync();

        var v = await new AdminService(db, Config("ana@exemplo.test")).CarregarAsync(CancellationToken.None);

        Assert.Equal(2, v.Totais.Usuarios);
        Assert.Equal(1, v.Totais.UsuariosNovos7d);
        Assert.Equal(1, v.Totais.Pesquisas);
        Assert.Equal(1, v.Totais.PesquisasNaLixeira);
        Assert.Equal(1, v.Totais.PesquisasPublicas);
        Assert.Equal(4, v.Totais.Respostas);
        Assert.Equal(1, v.Totais.RespostasLink);
        Assert.Equal(1, v.Totais.Recusas);
        Assert.Equal(1, v.Totais.LinksAbertos);
        Assert.Equal(1, v.Totais.Equipes);
        Assert.Equal(30, v.RespostasPorDia.Count);
        Assert.Equal(4, v.RespostasPorDia[^1].Count);

        var linhaAna = v.Usuarios.Single(u => u.Email == "ana@exemplo.test");
        Assert.Equal(1, linhaAna.Pesquisas);           // a da lixeira não conta
        Assert.Equal(3, linhaAna.Respostas);
        Assert.Equal(1, v.Usuarios.Single(u => u.Email == "bia@exemplo.test").EquipesComoMembro);

        Assert.Equal("Ativa", v.Pesquisas[0].Titulo);  // ativas primeiro, lixeira no fim
        Assert.True(v.Pesquisas[^1].NaLixeira);
        Assert.Equal("evento", v.Pesquisas[0].LinkSlug);
    }
}
