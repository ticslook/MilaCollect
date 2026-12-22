using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using MilaCollect.Api.Admin;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Data;
using MilaCollect.Shared;
using Xunit;

namespace MilaCollect.Web.Tests;

public class AdministracaoTests
{
    private const string AdminEmail = "admin@exemplo.test";
    private const string Segredo = "SEGREDO-DA-RESPOSTA-42";
    private const string NomeRespondente = "Fulano Respondente Secreto";

    private static IConfiguration Config(string? emails) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [AdminService.ConfigKey] = emails }).Build();

    private static AppDbContext NovoBanco() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static AdminService Servico(AppDbContext db) =>
        new(db, Config(AdminEmail), new ContaStatus(new MemoryCache(new MemoryCacheOptions()), null!), new EventLog(db, NullLogger<EventLog>.Instance), NullLogger<AdminService>.Instance);

    // ---------- Quem é administrador ----------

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

    // ---------- Versão do app ----------

    [Theory]
    [InlineData("MilaCollect/1.5.5 (Android 14)", "milacollect.com", "1.5.5")]
    [InlineData("Dalvik/2.1.0", "milacollect.com", null)]
    [InlineData("", "milacollect.ticslook.com", "1.1")]
    public void Versao_vem_do_User_Agent_ou_do_endereco_antigo(string ua, string host, string? esperado)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.UserAgent = ua;
        http.Request.Host = new HostString(host);
        Assert.Equal(esperado, AppVersions.FromRequest(http));
    }

    [Theory]
    [InlineData("1.1", true)]
    [InlineData("1.1–1.2", true)]
    [InlineData("1.4.2", true)]
    [InlineData("1.5.5", false)]
    [InlineData("1.3–1.5.4", false)]
    [InlineData("até 1.5.4", false)]
    public void Versoes_antigas_sao_as_de_1_1_a_1_4(string versao, bool antiga) => Assert.Equal(antiga, AppVersions.IsOld(versao));

    [Fact]
    public void Sem_User_Agent_nao_apaga_versao_melhor()
    {
        var user = new User { AppVersion = "1.1–1.2" };
        AppVersions.Record(user, new DefaultHttpContext(), AppVersions.SemVersao, substituir: false);
        Assert.Equal("1.1–1.2", user.AppVersion);
        var http = new DefaultHttpContext();
        http.Request.Headers.UserAgent = "MilaCollect/1.5.5 (Android 13)";
        AppVersions.Record(user, http, AppVersions.SemVersao, substituir: false);
        Assert.Equal("1.5.5", user.AppVersion);
    }

    // ---------- Consultas ----------

    private sealed record Cena(AppDbContext Db, User Admin, User Ana, User Bia, Form Ativa, Form Apagada);

    private static async Task<Cena> MontarAsync()
    {
        var db = NovoBanco();
        var admin = new User { Name = "Admin", Email = AdminEmail, GoogleSubject = "g-admin", CreatedAt = DateTime.UtcNow.AddDays(-40) };
        var ana = new User { Name = "Ana", Email = "ana@exemplo.test", GoogleSubject = "g-ana", CreatedAt = DateTime.UtcNow.AddDays(-20), AppVersion = "1.1–1.2", AppSeenAt = DateTime.UtcNow };
        var bia = new User { Name = "Bia", Email = "bia@exemplo.test", GoogleSubject = "g-bia", AppVersion = "1.5.5", AppSeenAt = DateTime.UtcNow };
        db.Users.AddRange(admin, ana, bia);
        var ativa = new Form { OwnerId = ana.Id, Title = "Ativa", Code = "AAA-01", Visibility = FormVisibility.Public };
        var apagada = new Form { OwnerId = ana.Id, Title = "Apagada", Code = "BBB-02", DeletedAt = DateTime.UtcNow };
        db.Forms.AddRange(ativa, apagada);
        // O dono também tem a linha dele na equipe: "com equipe" só conta quem tem mais alguém.
        db.FormMembers.Add(new FormMember { FormId = ativa.Id, UserId = ana.Id, Role = FormRole.Owner });
        db.FormMembers.Add(new FormMember { FormId = apagada.Id, UserId = ana.Id, Role = FormRole.Owner });
        db.FormMembers.Add(new FormMember { FormId = ativa.Id, UserId = bia.Id, Role = FormRole.Interviewer });
        var soDono = new Form { OwnerId = ana.Id, Title = "Só do dono", Code = "CCC-03" };
        db.Forms.Add(soDono);
        db.FormMembers.Add(new FormMember { FormId = soDono.Id, UserId = ana.Id, Role = FormRole.Owner });
        var lotado = new Form { OwnerId = ana.Id, Title = "Link lotado", Code = "DDD-04" };
        db.Forms.Add(lotado);
        db.PublicLinks.Add(new PublicLink { FormId = lotado.Id, Slug = "lotado", MaxResponses = 1 });
        db.Responses.Add(new Response { FormId = lotado.Id, ResponseUid = Guid.NewGuid(), Source = ResponseSource.Link });
        db.PublicLinks.Add(new PublicLink { FormId = ativa.Id, Slug = "evento" });
        for (int i = 0; i < 3; i++)
            db.Responses.Add(new Response
            {
                FormId = ativa.Id, ResponseUid = Guid.NewGuid(), SubmittedById = bia.Id, DeviceId = "aparelho-1", DeviceName = "Moto G",
                AppVersion = i == 2 ? "1.5.5" : null, ReceivedAt = DateTime.UtcNow.AddMinutes(i - 10),
                Source = i == 0 ? ResponseSource.Link : ResponseSource.App, AnswersJson = $"{{\"q1\":\"{Segredo}\"}}", RespondentName = NomeRespondente
            });
        db.Responses.Add(new Response { FormId = apagada.Id, ResponseUid = Guid.NewGuid(), Refused = true });
        db.RefreshTokens.Add(new RefreshToken { UserId = ana.Id, TokenHash = "h1", FamilyId = Guid.NewGuid(), ExpiresAt = DateTime.UtcNow.AddDays(30) });
        await db.SaveChangesAsync();
        return new Cena(db, admin, ana, bia, ativa, apagada);
    }

    [Fact]
    public async Task Visao_geral_conta_usuarios_pesquisas_respostas_e_lixeira()
    {
        var c = await MontarAsync();
        var v = await Servico(c.Db).VisaoGeralAsync(CancellationToken.None);

        Assert.Equal(3, v.Totais.Usuarios);
        Assert.Equal(1, v.Totais.UsuariosNovos7d);
        Assert.Equal(3, v.Totais.Pesquisas);
        Assert.Equal(1, v.Totais.PesquisasNaLixeira);
        Assert.Equal(1, v.Totais.PesquisasPublicas);
        Assert.Equal(1, v.Totais.PesquisasComEquipe);   // a "Só do dono" não conta
        Assert.Equal(1, v.Totais.LinksAtivos);          // o link lotado não conta
        Assert.Equal(5, v.Totais.Respostas);
        Assert.Equal(2, v.Totais.RespostasLink);
        Assert.Equal(1, v.Totais.Recusas);
        Assert.Equal(1, v.Totais.Aparelhos);
        Assert.Equal(30, v.RespostasPorDia.Count);
        Assert.Equal(5, v.RespostasPorDia.Sum(b => b.Count));
    }

    [Fact]
    public async Task Usuarios_com_busca_ordem_e_contagens()
    {
        var c = await MontarAsync();
        var s = Servico(c.Db);

        var todos = await s.UsuariosAsync(null, "nome", 1, CancellationToken.None);
        Assert.Equal(["Admin", "Ana", "Bia"], todos.Itens.Select(u => u.Nome).ToArray());
        var ana = todos.Itens.Single(u => u.Nome == "Ana");
        Assert.Equal(3, ana.Pesquisas);      // a da lixeira não conta
        Assert.Equal(4, ana.Respostas);
        Assert.Equal(3, todos.Itens.Single(u => u.Nome == "Bia").Enviadas);
        Assert.True(todos.Itens.Single(u => u.Nome == "Admin").Admin);

        var busca = await s.UsuariosAsync("BIA@", null, 1, CancellationToken.None);
        Assert.Equal("Bia", Assert.Single(busca.Itens).Nome);
    }

    [Fact]
    public async Task Pesquisas_incluem_a_lixeira_e_filtram()
    {
        var c = await MontarAsync();
        var s = Servico(c.Db);

        var todas = await s.PesquisasAsync(null, null, null, 1, CancellationToken.None);
        Assert.Equal(4, todas.Total);
        var ativa = todas.Itens.Single(f => f.Titulo == "Ativa");
        Assert.Equal("ativo", ativa.LinkSituacao);
        Assert.Equal(1, ativa.Membros);                // só a Bia; o dono não conta
        Assert.Equal(0, todas.Itens.Single(f => f.Titulo == "Só do dono").Membros);
        Assert.Equal("encerrado (limite de respostas)", todas.Itens.Single(f => f.Titulo == "Link lotado").LinkSituacao);

        var lixeira = await s.PesquisasAsync(null, "lixeira", null, 1, CancellationToken.None);
        Assert.Equal("Apagada", Assert.Single(lixeira.Itens).Titulo);

        var porCodigo = await s.PesquisasAsync("aaa-01", "ativas", null, 1, CancellationToken.None);
        Assert.Equal("Ativa", Assert.Single(porCodigo.Itens).Titulo);
        Assert.Equal(3, (await s.PesquisasAsync("ana@", "ativas", null, 1, CancellationToken.None)).Total);
    }

    [Fact]
    public async Task Aplicativo_mostra_versoes_e_destaca_as_antigas()
    {
        var c = await MontarAsync();
        var a = await Servico(c.Db).AplicativoAsync(CancellationToken.None);

        Assert.Equal("Ana", Assert.Single(a.Antigas).Nome);
        Assert.Contains(a.Versoes, v => v.Versao == "1.5.5" && !v.Antiga);
        var aparelho = Assert.Single(a.Aparelhos);
        Assert.Equal("Moto G", aparelho.Nome);
        Assert.Equal("1.5.5", aparelho.Versao);      // a do envio mais recente
        Assert.Equal("Bia", aparelho.Conta);
    }

    // ---------- Ações ----------

    [Fact]
    public async Task Admin_nao_bloqueia_a_si_mesmo()
    {
        var c = await MontarAsync();
        var ex = await Assert.ThrowsAsync<AdminException>(() => Servico(c.Db).BloquearAsync(c.Admin, c.Admin.Id, CancellationToken.None));
        Assert.Contains("própria", ex.Message);
        Assert.Null((await c.Db.Users.FindAsync(c.Admin.Id))!.BlockedAt);
    }

    [Fact]
    public async Task Bloquear_encerra_sessoes_e_registra_e_desbloquear_desfaz()
    {
        var c = await MontarAsync();
        var s = Servico(c.Db);

        await s.BloquearAsync(c.Admin, c.Ana.Id, CancellationToken.None);
        var ana = await c.Db.Users.FindAsync(c.Ana.Id);
        Assert.NotNull(ana!.BlockedAt);
        Assert.NotNull(ana.SessionsRevokedAt);
        Assert.All(c.Db.RefreshTokens.Where(t => t.UserId == c.Ana.Id), t => Assert.NotNull(t.RevokedAt));
        Assert.Contains(c.Db.AdminEvents, e => e.Kind == AdminEventKinds.ContaBloqueada && e.TargetUserId == c.Ana.Id && e.ActorId == c.Admin.Id);

        await s.DesbloquearAsync(c.Admin, c.Ana.Id, CancellationToken.None);
        Assert.Null((await c.Db.Users.FindAsync(c.Ana.Id))!.BlockedAt);
        Assert.Contains(c.Db.AdminEvents, e => e.Kind == AdminEventKinds.ContaDesbloqueada);
    }

    [Fact]
    public async Task Link_desativa_e_reativa_e_pesquisa_sai_da_lixeira()
    {
        var c = await MontarAsync();
        var s = Servico(c.Db);

        await s.AlterarLinkAsync(c.Admin, c.Ativa.Id, false, CancellationToken.None);
        Assert.False(c.Db.PublicLinks.Single(l => l.FormId == c.Ativa.Id).IsOpen);
        await s.AlterarLinkAsync(c.Admin, c.Ativa.Id, true, CancellationToken.None);
        Assert.True(c.Db.PublicLinks.Single(l => l.FormId == c.Ativa.Id).IsOpen);
        await Assert.ThrowsAsync<AdminException>(() => s.AlterarLinkAsync(c.Admin, c.Apagada.Id, false, CancellationToken.None));

        await s.RestaurarAsync(c.Admin, c.Apagada.Id, CancellationToken.None);
        Assert.Null(c.Db.Forms.IgnoreQueryFilters().Single(f => f.Id == c.Apagada.Id).DeletedAt);
        Assert.Equal(3, c.Db.AdminEvents.Count());
    }

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(true, null, false)]
    [InlineData(false, -60, true)]     // sessão emitida depois do encerramento
    [InlineData(false, 60, false)]     // sessão emitida antes do encerramento
    public void Sessao_vale_so_sem_bloqueio_e_depois_do_encerramento(bool bloqueada, int? encerradaDepoisSegundos, bool vale)
    {
        var emitida = DateTime.UtcNow.AddMinutes(-1);
        DateTime? encerrada = encerradaDepoisSegundos is int s ? emitida.AddSeconds(s) : null;
        Assert.Equal(vale, ContaStatus.Vale(new ContaStatus.Estado(bloqueada, encerrada), emitida));
        Assert.False(ContaStatus.Vale(null, emitida));   // conta apagada
    }

    // ---------- Site inteiro: autorização, bloqueio e sigilo das respostas ----------

    private sealed class Site : WebApplicationFactory<Program>
    {
        private readonly string _banco = Guid.NewGuid().ToString();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("Jwt:SigningKey", new string('k', 40));
            builder.UseSetting(AdminService.ConfigKey, AdminEmail);
            builder.ConfigureTestServices(s =>
            {
                s.RemoveAll<DbContextOptions<AppDbContext>>();
                s.RemoveAll(typeof(IDbContextOptionsConfiguration<AppDbContext>));
                s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(_banco));
                s.AddSingleton<IStartupFilter, EntrarTeste>();
            });
        }

        public async Task<Cena> SemearAsync()
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = new User { Name = "Admin", Email = AdminEmail, GoogleSubject = "g-admin" };
            var ana = new User { Name = "Ana", Email = "ana@exemplo.test", GoogleSubject = "g-ana" };
            var bia = new User { Name = "Bia", Email = "bia@exemplo.test", GoogleSubject = "g-bia" };
            db.Users.AddRange(admin, ana, bia);
            var form = new Form { OwnerId = ana.Id, Title = "Pesquisa da Ana", Code = "ANA-01" };
            db.Forms.Add(form);
            db.Responses.Add(new Response
            {
                FormId = form.Id, ResponseUid = Guid.NewGuid(), SubmittedById = ana.Id, DeviceId = "d1", DeviceName = "Aparelho da Ana",
                AnswersJson = $"{{\"q1\":\"{Segredo}\"}}", RespondentName = NomeRespondente
            });
            await db.SaveChangesAsync();
            return new Cena(db, admin, ana, bia, form, form);
        }

        public async Task<T> ComAsync<T>(Func<IServiceProvider, Task<T>> f)
        {
            using var scope = Services.CreateScope();
            return await f(scope.ServiceProvider);
        }
    }

    /// <summary>Login de teste: GET /teste/entrar?id=... cria o cookie do site para a conta (o Google não entra nos testes).</summary>
    private sealed class EntrarTeste : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, proximo) =>
            {
                if (ctx.Request.Path == "/teste/entrar" && Guid.TryParse(ctx.Request.Query["id"], out var id))
                {
                    var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
                    var u = await db.Users.FindAsync(id);
                    var identity = new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, u!.Id.ToString()), new Claim(ClaimTypes.Name, u.Name), new Claim(ClaimTypes.Email, u.Email)
                    ], AuthSchemes.Site);
                    await ctx.SignInAsync(AuthSchemes.Site, new ClaimsPrincipal(identity));
                    ctx.Response.StatusCode = 204;
                    return;
                }
                await proximo();
            });
            next(app);
        };
    }

    private static readonly string[] PaginasAdmin =
        ["/admin", "/admin/usuarios", "/admin/pesquisas", "/admin/aplicativo", "/admin/armazenamento", "/admin/registro"];

    private static HttpClient Cliente(Site site) => site.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Visitante_e_quem_nao_e_admin_recebem_404()
    {
        using var site = new Site();
        var c = await site.SemearAsync();

        using var visitante = Cliente(site);
        foreach (var p in PaginasAdmin)
            Assert.Equal(HttpStatusCode.NotFound, (await visitante.GetAsync(p)).StatusCode);

        using var ana = Cliente(site);
        await ana.GetAsync($"/teste/entrar?id={c.Ana.Id}");
        foreach (var p in PaginasAdmin)
        {
            using var r = await ana.GetAsync(p);
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.DoesNotContain("bia@exemplo.test", await r.Content.ReadAsStringAsync());
        }
        // Ações também: o POST nem chega à página.
        using var post = await ana.PostAsync("/admin/usuarios", new FormUrlEncodedContent(new Dictionary<string, string> { ["_handler"] = $"bloquear-{c.Bia.Id}" }));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        // E o menu do avatar não mostra o item.
        Assert.DoesNotContain("href=\"/admin\"", await (await ana.GetAsync("/pesquisas")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Admin_ve_todas_as_paginas_sem_o_conteudo_das_respostas()
    {
        using var site = new Site();
        var c = await site.SemearAsync();
        using var admin = Cliente(site);
        await admin.GetAsync($"/teste/entrar?id={c.Admin.Id}");

        foreach (var p in PaginasAdmin)
        {
            using var r = await admin.GetAsync(p);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var html = await r.Content.ReadAsStringAsync();
            Assert.Contains("Administração", html);
            Assert.DoesNotContain(Segredo, html);
            Assert.DoesNotContain(NomeRespondente, html);
        }
        Assert.Contains("ana@exemplo.test", await (await admin.GetAsync("/admin/usuarios")).Content.ReadAsStringAsync());
        Assert.Contains("Pesquisa da Ana", await (await admin.GetAsync("/admin/pesquisas")).Content.ReadAsStringAsync());
        Assert.Contains("href=\"/admin\"", await (await admin.GetAsync("/pesquisas")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Conta_bloqueada_sai_do_site_e_o_app_nao_sincroniza_nem_renova()
    {
        using var site = new Site();
        var c = await site.SemearAsync();

        using var ana = Cliente(site);
        await ana.GetAsync($"/teste/entrar?id={c.Ana.Id}");
        Assert.Equal(HttpStatusCode.OK, (await ana.GetAsync("/pesquisas")).StatusCode);

        var tokens = await site.ComAsync(sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return sp.GetRequiredService<TokenService>().IssueAsync(db.Users.Single(u => u.Id == c.Ana.Id), "teste");
        });
        using var app = site.CreateClient();
        app.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using (var antes = await app.PostAsJsonAsync("/api/sync", new { formId = "" }))
            Assert.NotEqual(HttpStatusCode.Unauthorized, antes.StatusCode);   // token válido: erro de validação, não de login

        await site.ComAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var admin = db.Users.Single(u => u.Id == c.Admin.Id);
            return await sp.GetRequiredService<AdminService>().BloquearAsync(admin, c.Ana.Id, CancellationToken.None);
        });

        // Site: o cookie deixa de valer (volta para "Entrar").
        using (var r = await ana.GetAsync("/pesquisas"))
        {
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.StartsWith("/entrar", r.Headers.Location!.PathAndQuery);
        }
        // App: sincronizar e renovar a sessão são recusados com a mensagem de conta bloqueada.
        using (var r = await app.PostAsJsonAsync("/api/sync", new { formId = "" }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Contains("conta_bloqueada", await r.Content.ReadAsStringAsync());
        }
        using (var r = await site.CreateClient().PostAsJsonAsync("/api/auth/refresh", new { refreshToken = tokens.RefreshToken }))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Contains("conta_bloqueada", await r.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Encerrar_sessoes_derruba_o_cookie_mas_a_conta_continua_ativa()
    {
        using var site = new Site();
        var c = await site.SemearAsync();
        using var bia = Cliente(site);
        await bia.GetAsync($"/teste/entrar?id={c.Bia.Id}");
        Assert.Equal(HttpStatusCode.OK, (await bia.GetAsync("/pesquisas")).StatusCode);

        await Task.Delay(1100);   // o cookie guarda a hora de emissão em segundos
        await site.ComAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await sp.GetRequiredService<AdminService>().EncerrarSessoesAsync(db.Users.Single(u => u.Id == c.Admin.Id), c.Bia.Id, CancellationToken.None);
        });
        Assert.Equal(HttpStatusCode.Redirect, (await bia.GetAsync("/pesquisas")).StatusCode);

        await Task.Delay(1100);
        await bia.GetAsync($"/teste/entrar?id={c.Bia.Id}");
        Assert.Equal(HttpStatusCode.OK, (await bia.GetAsync("/pesquisas")).StatusCode);
    }
}
