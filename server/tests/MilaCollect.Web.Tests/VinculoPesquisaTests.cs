using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Shared;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>
/// Respostas de uma pesquisa baixada do servidor vão para a original (pública ou de equipe); privada sem acesso é recusada;
/// cópias automáticas da regra antiga voltam para a original.
/// </summary>
public class VinculoPesquisaTests
{
    private sealed class Cenario
    {
        public AppDbContext Db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public User Dono = new() { GoogleSubject = "dono", Email = "dono@exemplo.com", Name = "Edson" };
        public User Celular = new() { GoogleSubject = "cel", Email = "cel@exemplo.com", Name = "Celular" };
        public Form Original = null!;
        public FormService Forms => new(Db);

        public Cenario(FormVisibility visibilidade)
        {
            Db.Users.AddRange(Dono, Celular);
            Original = new Form { OwnerId = Dono.Id, ClientFormId = "edson-teste", Title = "Edson Teste (SITE)", Code = "MPM2-R3JG",
                Visibility = visibilidade, CurrentVersion = 2, CreatedAt = DateTime.UtcNow.AddDays(-1) };
            Original.Members.Add(new FormMember { UserId = Dono.Id, Role = FormRole.Owner });
            Db.Forms.Add(Original);
            Db.SaveChanges();
        }

        /// <summary>Como a regra antiga fazia: cópia na conta do celular com a resposta dentro.</summary>
        public (Form Copia, Response Resposta) CopiaAutomatica()
        {
            var copia = new Form { OwnerId = Celular.Id, ClientFormId = Original.ClientFormId, Title = Original.Title, Code = "XXXX-YYYY" };
            copia.Members.Add(new FormMember { UserId = Celular.Id, Role = FormRole.Owner });
            copia.Versions.Add(new FormVersion { Version = 2, DefinitionJson = "{}" });
            var r = new Response { ResponseUid = Guid.NewGuid(), FormId = copia.Id, FormVersion = 2, SubmittedById = Celular.Id,
                DeviceName = "Moto G", RespondentName = "Celular", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            r.Media.Add(new MediaFile { FileName = "r1_foto.jpg", ObjectKey = $"forms/{copia.Id}/r1_foto.jpg", UploadedAt = DateTime.UtcNow });
            Db.Forms.Add(copia);
            Db.Responses.Add(r);
            Db.SaveChanges();
            return (copia, r);
        }
    }

    [Fact]
    public async Task Publica_baixada_por_outra_conta_vai_para_a_original_sem_papel()
    {
        var c = new Cenario(FormVisibility.Public);
        var (form, role, created) = await c.Forms.ResolveAsync(c.Celular, "edson-teste", c.Original.Id, "Edson Teste (SITE)", 2, default);
        Assert.Equal(c.Original.Id, form.Id);
        Assert.Null(role);           // não vira editor: não publica versão, só envia respostas
        Assert.False(created);
        Assert.False(FormService.CanEdit(role));
        Assert.Empty(c.Db.Forms.Where(f => f.OwnerId == c.Celular.Id));
    }

    [Fact]
    public async Task Privada_sem_acesso_e_recusada_sem_criar_copia()
    {
        var c = new Cenario(FormVisibility.Private);
        var ex = await Assert.ThrowsAsync<FormException>(() => c.Forms.ResolveAsync(c.Celular, "edson-teste", c.Original.Id, "x", 2, default));
        Assert.Equal(403, ex.Status);
        Assert.Equal("pesquisa_privada", ex.Code);
        Assert.Empty(c.Db.Forms.Where(f => f.OwnerId == c.Celular.Id));
    }

    [Fact]
    public async Task Entrevistador_da_equipe_vai_para_a_original_com_o_papel()
    {
        var c = new Cenario(FormVisibility.Private);
        c.Db.FormMembers.Add(new FormMember { FormId = c.Original.Id, UserId = c.Celular.Id, Role = FormRole.Interviewer });
        c.Db.SaveChanges();
        var (form, role, _) = await c.Forms.ResolveAsync(c.Celular, "edson-teste", c.Original.Id, "x", 2, default);
        Assert.Equal(c.Original.Id, form.Id);
        Assert.Equal(FormRole.Interviewer, role);
    }

    [Fact]
    public async Task Pesquisa_criada_no_aparelho_sem_id_do_servidor_continua_na_conta_de_quem_envia()
    {
        var c = new Cenario(FormVisibility.Public);
        var (form, role, created) = await c.Forms.ResolveAsync(c.Celular, "minha-local", null, "Minha", 1, default);
        Assert.True(created);
        Assert.Equal(c.Celular.Id, form.OwnerId);
        Assert.Equal(FormRole.Owner, role);
    }

    [Fact]
    public async Task Publicar_pesquisa_publica_de_outra_pessoa_e_recusado()
    {
        var c = new Cenario(FormVisibility.Public);
        var def = new MilaCollect.Models.FormDefinition { Id = "edson-teste", Title = "Edson Teste (SITE)",
            Blocks = { new MilaCollect.Models.FormBlock { Questions = { new MilaCollect.Models.Question { Id = "q1", Text = "Nome", Type = MilaCollect.Models.QuestionType.Text } } } } };
        var req = new PublishRequest("edson-teste", c.Original.Id, 3, 2, "Edson Teste (SITE)", MilaCollect.Services.FormFileCodec.Serialize(def));
        var ex = await Assert.ThrowsAsync<FormException>(() => c.Forms.PublishAsync(c.Celular, req));
        Assert.Equal(403, ex.Status);
    }

    [Fact]
    public async Task Copia_automatica_volta_para_a_original_e_some()
    {
        var c = new Cenario(FormVisibility.Public);
        var (copia, resposta) = c.CopiaAutomatica();
        var moves = await StrayCopies.FindAsync(c.Db, c.Celular.Id, c.Original);
        var m = Assert.Single(moves);
        Assert.Equal(1, m.Responses);
        Assert.True(m.DeleteCopy);

        Assert.Equal(1, await StrayCopies.ApplyAsync(c.Db, moves));
        var r = c.Db.Responses.Include(x => x.Media).Single(x => x.ResponseUid == resposta.ResponseUid);
        Assert.Equal(c.Original.Id, r.FormId);
        Assert.Equal(2, r.FormVersion);
        Assert.Equal("Moto G", r.DeviceName);
        Assert.Equal($"forms/{copia.Id}/r1_foto.jpg", r.Media.Single().ObjectKey); // a foto continua no mesmo lugar do B2
        Assert.False(c.Db.Forms.Any(f => f.Id == copia.Id));

        // De novo: nada a fazer, nada duplica.
        Assert.Empty(await StrayCopies.FindAsync(c.Db, c.Celular.Id, c.Original));
        Assert.Equal(1, c.Db.Responses.Count());
    }

    [Fact]
    public async Task Duplicada_no_app_tem_outro_id_e_nao_e_tocada()
    {
        var c = new Cenario(FormVisibility.Public);
        var dup = new Form { OwnerId = c.Celular.Id, ClientFormId = Guid.NewGuid().ToString("N"), Title = "Edson Teste (SITE) (cópia)", Code = "DUPL-0001" };
        dup.Members.Add(new FormMember { UserId = c.Celular.Id, Role = FormRole.Owner });
        c.Db.Forms.Add(dup);
        c.Db.SaveChanges();
        Assert.Empty(await StrayCopies.FindAsync(c.Db, c.Celular.Id, c.Original));
    }

    [Fact]
    public async Task Copia_com_respostas_de_outras_pessoas_fica_so_sem_as_desta()
    {
        var c = new Cenario(FormVisibility.Public);
        var (copia, _) = c.CopiaAutomatica();
        c.Db.Responses.Add(new Response { ResponseUid = Guid.NewGuid(), FormId = copia.Id, FormVersion = 2, Source = ResponseSource.Link,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        c.Db.SaveChanges();
        var moves = await StrayCopies.FindAsync(c.Db, c.Celular.Id, c.Original);
        Assert.False(Assert.Single(moves).DeleteCopy);
        await StrayCopies.ApplyAsync(c.Db, moves);
        Assert.True(c.Db.Forms.Any(f => f.Id == copia.Id));
        Assert.Equal(1, c.Db.Responses.Count(r => r.FormId == copia.Id));
        Assert.Equal(1, c.Db.Responses.Count(r => r.FormId == c.Original.Id));
    }

    [Fact]
    public async Task Copia_da_propria_pesquisa_do_dono_nao_existe()
    {
        var c = new Cenario(FormVisibility.Public);
        Assert.Empty(await StrayCopies.FindAsync(c.Db, c.Dono.Id, c.Original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reparo_na_subida_so_aplica_com_a_configuracao(bool aplicar)
    {
        var c = new Cenario(FormVisibility.Private);
        var (copia, resposta) = c.CopiaAutomatica();
        c.Db.FormMembers.Add(new FormMember { FormId = c.Original.Id, UserId = c.Celular.Id, Role = FormRole.Interviewer });
        c.Db.SaveChanges();

        await StrayCopies.RunAtStartupAsync(c.Db, NullLogger.Instance, aplicar);
        var formId = c.Db.Responses.Single(r => r.ResponseUid == resposta.ResponseUid).FormId;
        Assert.Equal(aplicar ? c.Original.Id : copia.Id, formId);
        Assert.Equal(!aplicar, c.Db.Forms.Any(f => f.Id == copia.Id));
    }
}
