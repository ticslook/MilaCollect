using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Api.Storage;
using MilaCollect.Shared;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>Lixeira das pesquisas (30 dias) e o código de uso único do painel no app.</summary>
public class LixeiraTests
{
    private sealed class FakeStorage : IMediaStorage
    {
        public List<string> Deleted { get; } = new();
        public bool IsConfigured => true;
        public string GetUploadUrl(string objectKey, string contentType, TimeSpan? validFor = null) => "";
        public string GetDownloadUrl(string objectKey, string? downloadFileName = null, TimeSpan? validFor = null) => "";
        public Task<bool> ExistsAsync(string objectKey, CancellationToken ct = default) => Task.FromResult(true);
        public Task<long?> GetSizeAsync(string objectKey, CancellationToken ct = default) => Task.FromResult<long?>(1);
        public Task DeleteAsync(IEnumerable<string> objectKeys, CancellationToken ct = default) { Deleted.AddRange(objectKeys); return Task.CompletedTask; }
        public Task UploadAsync(string objectKey, Stream content, string contentType, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed record Cena(AppDbContext Db, User Dono, User Editor, Form Pesquisa, FormTrash Lixeira, FakeStorage Storage);

    private static Cena Montar(FormVisibility vis = FormVisibility.Public)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var dono = new User { GoogleSubject = "d", Email = "d@exemplo.com", Name = "Dono" };
        var editor = new User { GoogleSubject = "e", Email = "e@exemplo.com", Name = "Editor" };
        db.Users.AddRange(dono, editor);
        var f = new Form { OwnerId = dono.Id, ClientFormId = "pesquisa-app", Title = "Cacau", Code = "AAAA-BBBB", Visibility = vis };
        f.Members.Add(new FormMember { UserId = dono.Id, Role = FormRole.Owner });
        f.Members.Add(new FormMember { UserId = editor.Id, Role = FormRole.Editor });
        f.Versions.Add(new FormVersion { Version = 1, DefinitionJson = "{}" });
        db.Forms.Add(f);
        var r = new Response { ResponseUid = Guid.NewGuid(), FormId = f.Id, FormVersion = 1 };
        r.Media.Add(new MediaFile { FileName = "r1_q1.jpg", ObjectKey = "forms/x/r1_q1.jpg" });
        db.Responses.Add(r);
        db.SaveChanges();
        var storage = new FakeStorage();
        return new Cena(db, dono, editor, f, new FormTrash(db, storage, NullLogger<FormTrash>.Instance), storage);
    }

    [Fact]
    public async Task Na_lixeira_some_da_lista_da_busca_e_da_sincronizacao()
    {
        var c = Montar();
        await c.Lixeira.MoveToTrashAsync(c.Pesquisa.Id, c.Dono.Id);
        c.Db.ChangeTracker.Clear();
        var forms = new FormService(c.Db);

        Assert.Empty(await forms.ListForUserAsync(c.Editor.Id));
        Assert.Empty(await forms.ListPublicAsync("cacau"));
        Assert.Empty(await forms.VersionsAsync(c.Editor.Id, new[] { c.Pesquisa.Id }));
        await Assert.ThrowsAsync<FormException>(() => forms.DownloadAsync(c.Pesquisa.Id, c.Editor.Id));

        // O app manda respostas: recusa com a mensagem clara (com o id do servidor e pelo id do app, na conta do dono).
        var ex = await Assert.ThrowsAsync<FormException>(() => forms.ResolveAsync(c.Editor, "pesquisa-app", c.Pesquisa.Id, "x", 1, default));
        Assert.Equal("pesquisa_apagada", ex.Code);
        ex = await Assert.ThrowsAsync<FormException>(() => forms.ResolveAsync(c.Dono, "pesquisa-app", null, "x", 1, default));
        Assert.Equal("pesquisa_apagada", ex.Code);

        var item = Assert.Single(await c.Lixeira.ListAsync(c.Dono.Id));
        Assert.Equal(1, item.ResponseCount);
        Assert.Empty(await c.Lixeira.ListAsync(c.Editor.Id));
    }

    [Fact]
    public async Task So_o_dono_apaga_e_restaurar_devolve_tudo()
    {
        var c = Montar();
        await Assert.ThrowsAsync<FormException>(() => c.Lixeira.MoveToTrashAsync(c.Pesquisa.Id, c.Editor.Id));
        await c.Lixeira.MoveToTrashAsync(c.Pesquisa.Id, c.Dono.Id);
        await Assert.ThrowsAsync<FormException>(() => c.Lixeira.RestoreAsync(c.Pesquisa.Id, c.Editor.Id));
        await c.Lixeira.RestoreAsync(c.Pesquisa.Id, c.Dono.Id);
        c.Db.ChangeTracker.Clear();

        var lista = await new FormService(c.Db).ListForUserAsync(c.Editor.Id);
        Assert.Equal(1, Assert.Single(lista).ResponseCount);
        Assert.Empty(await c.Lixeira.ListAsync(c.Dono.Id));
    }

    [Fact]
    public async Task Apagar_de_vez_leva_respostas_e_midia_e_a_limpeza_respeita_os_30_dias()
    {
        var c = Montar();
        await Assert.ThrowsAsync<FormException>(() => c.Lixeira.PurgeAsync(c.Pesquisa.Id, c.Dono.Id)); // precisa estar na lixeira
        await c.Lixeira.MoveToTrashAsync(c.Pesquisa.Id, c.Dono.Id);

        Assert.Equal(0, await c.Lixeira.PurgeExpiredAsync(DateTime.UtcNow.AddDays(29)));
        Assert.Equal(1, await c.Lixeira.PurgeExpiredAsync(DateTime.UtcNow.AddDays(31)));

        Assert.Equal(0, await c.Db.Forms.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await c.Db.Responses.CountAsync());
        Assert.Equal(0, await c.Db.MediaFiles.CountAsync());
        Assert.Equal(new[] { "forms/x/r1_q1.jpg" }, c.Storage.Deleted);
    }

    [Fact]
    public void Codigo_do_painel_no_app_vale_uma_vez_so()
    {
        var sessions = new AppWebSessions(new MemoryCache(new MemoryCacheOptions()));
        var id = Guid.NewGuid();
        var code = sessions.Issue(id, "/pesquisas/x/painel");
        Assert.Equal((id, "/pesquisas/x/painel"), sessions.Redeem(code));
        Assert.Null(sessions.Redeem(code));
        Assert.Null(sessions.Redeem("inventado"));
    }
}
