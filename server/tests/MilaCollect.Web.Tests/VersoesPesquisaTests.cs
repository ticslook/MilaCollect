using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Shared;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>POST /api/forms/versions: o app descobre versão nova sem baixar o questionário.</summary>
public class VersoesPesquisaTests
{
    private static (AppDbContext Db, User Dono, User Outro) Banco()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var dono = new User { GoogleSubject = "d", Email = "d@exemplo.com", Name = "Dono" };
        var outro = new User { GoogleSubject = "o", Email = "o@exemplo.com", Name = "Outro" };
        db.Users.AddRange(dono, outro);
        db.SaveChanges();
        return (db, dono, outro);
    }

    private static Form Pesquisa(AppDbContext db, User dono, FormVisibility vis, params int[] versoes)
    {
        var f = new Form { OwnerId = dono.Id, ClientFormId = Guid.NewGuid().ToString("N"), Title = "P", Code = Guid.NewGuid().ToString("N")[..9], Visibility = vis };
        f.Members.Add(new FormMember { UserId = dono.Id, Role = FormRole.Owner });
        foreach (var v in versoes) f.Versions.Add(new FormVersion { Version = v, DefinitionJson = "{}" });
        db.Forms.Add(f);
        db.SaveChanges();
        return f;
    }

    [Fact]
    public async Task Devolve_a_maior_versao_publicada_de_cada_pesquisa_que_a_pessoa_pode_baixar()
    {
        var (db, dono, outro) = Banco();
        var equipe = Pesquisa(db, dono, FormVisibility.Private, 1, 2, 3);
        db.FormMembers.Add(new FormMember { FormId = equipe.Id, UserId = outro.Id, Role = FormRole.Interviewer });
        var publica = Pesquisa(db, dono, FormVisibility.Public, 1, 2);
        var privada = Pesquisa(db, dono, FormVisibility.Private, 1, 4);
        var semVersao = Pesquisa(db, dono, FormVisibility.Public);
        db.SaveChanges();

        var r = await new FormService(db).VersionsAsync(outro.Id, new[] { equipe.Id, publica.Id, privada.Id, semVersao.Id, Guid.NewGuid(), equipe.Id });
        Assert.Equal(2, r.Count);
        Assert.Equal(3, r.Single(x => x.Id == equipe.Id).Version);
        Assert.Equal(2, r.Single(x => x.Id == publica.Id).Version);
        Assert.DoesNotContain(r, x => x.Id == privada.Id); // perdeu o acesso: o app não oferece atualização
    }

    [Fact]
    public async Task Lista_vazia_nao_consulta_nada()
    {
        var (db, _, outro) = Banco();
        Assert.Empty(await new FormService(db).VersionsAsync(outro.Id, Array.Empty<Guid>()));
    }
}
