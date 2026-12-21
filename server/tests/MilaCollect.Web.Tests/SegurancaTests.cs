using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using MilaCollect.Api.Auth;
using MilaCollect.Api.Forms;
using MilaCollect.Models;
using MilaCollect.Shared;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>Correções da revisão de segurança (dez/2026).</summary>
public class SegurancaTests
{
    private static FormDefinition Pesquisa() => new()
    {
        Blocks =
        {
            new FormBlock
            {
                Questions =
                {
                    new Question { Id = "nome", Text = "Nome", Type = QuestionType.Text },
                    new Question { Id = "termo", Text = "Termo", Type = QuestionType.Consent }
                }
            }
        }
    };

    // ---------- Item 1: respostas do link público ----------

    [Fact]
    public void Link_publico_descarta_chaves_que_nao_sao_da_pesquisa()
    {
        var clean = PublicLinkService.Clean(Pesquisa(), new()
        {
            ["nome"] = " Ana ",
            ["nome_outro"] = "x",
            ["termo__em"] = "2026-12-18 10:00",
            ["_loc_entrevista"] = "-8.7;-63.9",
            ["lixo"] = new string('a', 5000),
            ["outra"] = "b"
        });
        Assert.Equal(["_loc_entrevista", "nome", "nome_outro", "termo__em"], clean.Keys.Order().ToArray());
        Assert.Equal("Ana", clean["nome"]);
    }

    [Fact]
    public void Link_publico_recusa_resposta_grande_demais()
    {
        var ex = Assert.Throws<FormException>(() => PublicLinkService.Clean(Pesquisa(),
            new() { ["nome"] = new string('a', PublicLinkService.MaxAnswerChars + 1) }));
        Assert.Equal("resposta_grande", ex.Code);
    }

    // ---------- Item 4: assinatura da foto ----------

    [Theory]
    [InlineData("image/jpeg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, true)]
    [InlineData("image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, true)]
    [InlineData("image/jpeg", new byte[] { 0x3C, 0x68, 0x74, 0x6D, 0x6C }, false)]   // "<html"
    [InlineData("image/png", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, false)]
    public void Foto_confere_os_primeiros_bytes(string tipo, byte[] bytes, bool esperado)
    {
        using var ms = new MemoryStream();
        ms.Write(bytes);
        Assert.Equal(esperado, PublicLinkService.LooksLike(ms, tipo));
    }

    // ---------- Item 3: código de uso único + PKCE ----------

    private static MobileLoginCodes Codigos() => new(new MemoryCache(new MemoryCacheOptions()));

    [Fact]
    public void Codigo_do_app_vale_uma_vez_e_so_com_o_segredo()
    {
        var codes = Codigos();
        var user = Guid.NewGuid();
        var verifier = new string('v', 50);
        var challenge = MobileLoginCodes.ChallengeFor(verifier);
        Assert.True(MobileLoginCodes.IsValidChallenge(challenge));

        var code = codes.Issue(user, challenge);
        Assert.Equal(user, codes.Redeem(code, verifier));
        Assert.Null(codes.Redeem(code, verifier)); // segunda vez não vale
    }

    [Fact]
    public void Codigo_capturado_sem_o_segredo_nao_vale()
    {
        var codes = Codigos();
        var code = codes.Issue(Guid.NewGuid(), MobileLoginCodes.ChallengeFor(new string('v', 50)));
        Assert.Null(codes.Redeem(code, new string('x', 50)));
        Assert.Null(codes.Redeem(code, new string('v', 50))); // a tentativa errada já queimou o código
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curto")]
    [InlineData("com espaço e símbolos!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!")]
    public void Challenge_invalido_e_recusado(string? challenge) => Assert.False(MobileLoginCodes.IsValidChallenge(challenge));

    // ---------- Item 8: convite aberto ----------

    [Theory]
    [InlineData(FormRole.Interviewer, true)]
    [InlineData(FormRole.Editor, false)]
    [InlineData(FormRole.Owner, false)]
    public void Convite_sem_email_so_para_entrevistador(FormRole papel, bool permitido) =>
        Assert.Equal(permitido, FormService.OpenInviteAllowed(papel));

    // ---------- Itens 1 e 2: site inteiro (sem banco) ----------

    private sealed class Site(int? linkPublicoPorIp = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("Jwt:SigningKey", new string('k', 40));
            if (linkPublicoPorIp is int n) builder.UseSetting("Limites:LinkPublicoPorIp", n.ToString());
        }
    }

    /// <summary>Envia pelo link público com o IP real (último do X-Forwarded-For) informado. JSON inválido de propósito:
    /// o limite conta antes de ler o corpo, e o banco nem é consultado.</summary>
    private static async Task<HttpStatusCode> EnviarAsync(HttpClient client, string slug, string xForwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/public/{slug}/responses")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json")
        };
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", xForwardedFor);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task Evento_com_100_pessoas_no_mesmo_WiFi_nao_e_barrado()
    {
        // Plateia inteira atrás do mesmo IP (Wi-Fi do auditório): com o padrão (600 a cada 10 min) ninguém recebe 429.
        using var site = new Site();
        using var client = site.CreateClient();
        for (int i = 0; i < 100; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await EnviarAsync(client, "evento", "198.51.100.7"));
    }

    [Fact]
    public async Task Limite_do_link_publico_e_por_pesquisa()
    {
        // Limite baixo (configurável): a 11ª do mesmo IP na mesma pesquisa é barrada; outra pesquisa tem a sua cota.
        using var site = new Site(linkPublicoPorIp: 10);
        using var client = site.CreateClient();
        for (int i = 0; i < 10; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await EnviarAsync(client, "pesquisa-a", "198.51.100.7"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await EnviarAsync(client, "pesquisa-a", "198.51.100.7"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await EnviarAsync(client, "PESQUISA-A", "198.51.100.7"));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await EnviarAsync(client, "pesquisa-b", "198.51.100.7"));
    }

    [Fact]
    public async Task Link_publico_recusa_corpo_acima_de_512_KB()
    {
        // Kestrel de verdade: o servidor de teste em memória não aplica limite de tamanho do corpo.
        using var site = new Site();
        site.UseKestrel(0);
        site.StartServer();
        using var client = site.CreateClient();
        var json = "{\"responseUid\":\"" + Guid.NewGuid() + "\",\"answers\":{\"a\":\"" + new string('a', 600 * 1024) + "\"}}";
        using var response = await client.PostAsync("/api/public/teste/responses", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task X_Forwarded_For_inventado_nao_fura_o_limite_por_IP()
    {
        using var site = new Site(linkPublicoPorIp: 30);
        using var client = site.CreateClient();
        HttpStatusCode last = 0;
        // O visitante inventa um IP diferente a cada envio; o proxy acrescenta o IP real (sempre o mesmo) no fim.
        // Só o último conta (ForwardLimit = 1), então o limite de 30 envios vale mesmo assim.
        for (int i = 0; i < 31; i++)
            last = await EnviarAsync(client, "teste", $"203.0.113.{i}, 198.51.100.7");
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task Troca_com_codigo_inventado_e_recusada()
    {
        using var site = new Site();
        using var client = site.CreateClient();
        using var response = await client.PostAsync("/api/auth/troca", new StringContent(
            "{\"code\":\"abc\",\"codeVerifier\":\"" + new string('v', 50) + "\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_do_app_com_challenge_invalido_volta_com_erro()
    {
        using var site = new Site();
        using var client = site.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.GetAsync("/mobileauth/Google?code_challenge=curto");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("milacollect://#error=login_invalido", response.Headers.Location?.OriginalString);
    }
}
