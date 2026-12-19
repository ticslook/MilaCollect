using Microsoft.Extensions.Configuration;
using MilaCollect.Api;
using Xunit;

namespace MilaCollect.Web.Tests;

public class AppReleaseTests
{
    private static IConfiguration Config(params (string, string?)[] valores) =>
        new ConfigurationBuilder().AddInMemoryCollection(valores.Select(v => KeyValuePair.Create(v.Item1, v.Item2))).Build();

    [Fact]
    public void Le_as_variaveis_do_render()
    {
        var r = AppRelease.From(Config(
            ("Site:ApkUrl", "https://github.com/ticslook/MilaCollect/releases/latest/download/MilaCollect.apk"),
            ("Site:ApkVersao", "1.5.0"), ("Site:ApkVersionCode", "7"), ("Site:ApkTamanho", "37,5 MB"),
            ("Site:ApkNotas", "Atualização dentro do app | Correções\nOutra linha"), ("Site:ApkMinimoObrigatorio", "5")));
        Assert.Equal("1.5.0", r.VersionName);
        Assert.Equal(7, r.VersionCode);
        Assert.Equal(5, r.MinimumVersionCode);
        Assert.Equal(new[] { "Atualização dentro do app", "Correções", "Outra linha" }, r.Notes);
        Assert.StartsWith("https://github.com/", r.Url);
    }

    [Theory]
    [InlineData("http://exemplo.com/a.apk", "7")]
    [InlineData("", "7")]
    [InlineData("https://exemplo.com/a.apk", "")]
    [InlineData("https://exemplo.com/a.apk", "abc")]
    public void Sem_link_https_ou_sem_versionCode_nao_oferece_nada(string url, string code)
    {
        var r = AppRelease.From(Config(("Site:ApkUrl", url), ("Site:ApkVersionCode", code), ("Site:ApkMinimoObrigatorio", "7")));
        Assert.Equal(0, r.VersionCode);
        Assert.Null(r.Url);
        Assert.Equal(0, r.MinimumVersionCode);
    }

    [Fact]
    public void Minimo_obrigatorio_nao_passa_da_versao_oferecida()
    {
        var r = AppRelease.From(Config(("Site:ApkUrl", "https://exemplo.com/a.apk"), ("Site:ApkVersionCode", "7"),
            ("Site:ApkMinimoObrigatorio", "99")));
        Assert.Equal(7, r.MinimumVersionCode);
    }
}
