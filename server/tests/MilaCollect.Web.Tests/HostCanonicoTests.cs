using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using MilaCollect.Web.Publico;
using Xunit;

namespace MilaCollect.Web.Tests;

public class HostCanonicoTests
{
    private const string Principal = "milacollect.com";

    [Theory]
    [InlineData("milacollect.com.br")]
    [InlineData("www.milacollect.com")]
    [InlineData("www.milacollect.com.br")]
    [InlineData("milacollect.ticslook.com")]
    [InlineData("milacollect.onrender.com")]
    [InlineData("MilaCollect.Com.Br:443")]
    public void Outros_enderecos_vao_para_o_principal(string host) =>
        Assert.Equal("https://milacollect.com/pesquisas?x=1",
            HostCanonico.Destino(Principal, "GET", host, "/pesquisas", "?x=1"));

    [Fact]
    public void Mantem_caminho_com_acentos_e_raiz()
    {
        Assert.Equal("https://milacollect.com/", HostCanonico.Destino(Principal, "GET", "milacollect.com.br", "", ""));
        Assert.Equal("https://milacollect.com/r/pesquisa%20a",
            HostCanonico.Destino(Principal, "HEAD", "milacollect.com.br", "/r/pesquisa a", ""));
    }

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/api/sync")]
    [InlineData("/API/forms")]
    [InlineData("/mobileauth/Google")]
    [InlineData("/signin-google")]
    [InlineData("/_blazor")]
    [InlineData("/_blazor/negotiate")]
    [InlineData("/_framework/blazor.web.js")]
    public void Api_login_do_app_e_blazor_nao_redirecionam(string path) =>
        Assert.Null(HostCanonico.Destino(Principal, "GET", "milacollect.ticslook.com", path, ""));

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("OPTIONS")]
    public void So_GET_e_HEAD_redirecionam(string method) =>
        Assert.Null(HostCanonico.Destino(Principal, method, "milacollect.ticslook.com", "/r/abc", ""));

    [Theory]
    [InlineData("milacollect.com")]
    [InlineData("MILACOLLECT.COM:443")]
    [InlineData("localhost:5215")]
    [InlineData("127.0.0.1")]
    public void Principal_e_computador_local_seguem(string host) =>
        Assert.Null(HostCanonico.Destino(Principal, "GET", host, "/pesquisas", ""));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Sem_configuracao_fica_desligado(string? canonical) =>
        Assert.Null(HostCanonico.Destino(canonical, "GET", "milacollect.ticslook.com", "/", ""));

    [Fact]
    public void Aceita_configuracao_com_esquema_e_barra() =>
        Assert.Equal("https://milacollect.com/baixar",
            HostCanonico.Destino("https://MilaCollect.com/", "GET", "milacollect.com.br", "/baixar", ""));

    [Theory]
    [InlineData("GET", "milacollect.ticslook.com", "/pesquisas", 301, "https://milacollect.com/pesquisas?a=b")]
    [InlineData("GET", "milacollect.ticslook.com", "/api/health", 200, null)]
    [InlineData("POST", "milacollect.com.br", "/r/abc", 200, null)]
    [InlineData("GET", "milacollect.com", "/pesquisas", 200, null)]
    public async Task Middleware_responde_301_ou_segue(string method, string host, string path, int status, string? location)
    {
        var resposta = await RodarAsync(Principal, method, host, path, "?a=b");
        Assert.Equal(status, resposta.StatusCode);
        Assert.Equal(location, resposta.Headers.Location.ToString() is { Length: > 0 } l ? l : null);
    }

    [Fact]
    public async Task Middleware_desligado_sem_configuracao()
    {
        var resposta = await RodarAsync("", "GET", "milacollect.ticslook.com", "/pesquisas", "");
        Assert.Equal(200, resposta.StatusCode);
    }

    private static async Task<HttpResponse> RodarAsync(string canonical, string method, string host, string path, string query)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [HostCanonico.ConfigKey] = canonical })
            .Build();
        var app = new ApplicationBuilder(new EmptyServices());
        app.UseHostCanonico(config);
        app.Run(ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; });

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Request.Host = new HostString(host);
        ctx.Request.Path = path;
        ctx.Request.QueryString = new QueryString(query);
        await app.Build()(ctx);
        return ctx.Response;
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
