using Microsoft.Extensions.Configuration;
using MilaCollect.Shared;

namespace MilaCollect.Api;

/// <summary>
/// Versão mais nova do app para Android, lida das variáveis do Render (sem banco):
/// Site__ApkVersao (ex. 1.5.0), Site__ApkVersionCode (ex. 7), Site__ApkUrl (HTTPS), Site__ApkTamanho,
/// Site__ApkNotas (o que mudou; linhas separadas por "|" ou quebra de linha) e
/// Site__ApkMinimoObrigatorio (versionCode mínimo: abaixo dele o app pede para atualizar antes de continuar).
/// </summary>
public static class AppRelease
{
    public static AppLatestResponse From(IConfiguration config)
    {
        var url = config["Site:ApkUrl"] is { Length: > 0 } u && Uri.TryCreate(u.Trim(), UriKind.Absolute, out var uri)
                  && uri.Scheme == Uri.UriSchemeHttps ? uri.ToString() : null;
        var code = Int(config["Site:ApkVersionCode"]);
        var minimo = Int(config["Site:ApkMinimoObrigatorio"]);
        var versao = config["Site:ApkVersao"]?.Trim();
        // Sem link ou sem versionCode, o app não oferece nada (versionCode 0).
        if (url is null || code <= 0) return new AppLatestResponse(versao, 0, null, null, [], 0);
        var notas = (config["Site:ApkNotas"] ?? "")
            .Split(['|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(20).ToArray();
        return new AppLatestResponse(versao, code, url, config["Site:ApkTamanho"]?.Trim(), notas, Math.Min(minimo, code));
    }

    private static int Int(string? s) => int.TryParse(s?.Trim(), out var n) && n > 0 ? n : 0;
}
