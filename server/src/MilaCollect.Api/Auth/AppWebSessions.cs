using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;

namespace MilaCollect.Api.Auth;

/// <summary>
/// Abrir páginas do site dentro do app (painel da pesquisa numa WebView) já logado, sem pôr token na URL:
/// o app pede um código de uso único (60 s) com o token dele e a WebView abre /conta/app?c=..., que troca o
/// código por um cookie do site de curta duração (marcado "mc_app": o site esconde o cabeçalho e o rodapé).
/// </summary>
public sealed class AppWebSessions(IMemoryCache cache)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan CookieLifetime = TimeSpan.FromHours(2);
    public const string AppClaim = "mc_app";

    private sealed record Entry(Guid UserId, string Path);

    public string Issue(Guid userId, string path)
    {
        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        cache.Set(Key(code), new Entry(userId, path), Lifetime);
        return code;
    }

    /// <summary>Usa o código (uma vez só).</summary>
    public (Guid UserId, string Path)? Redeem(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 100) return null;
        var key = Key(code);
        if (!cache.TryGetValue(key, out Entry? entry) || entry is null) return null;
        cache.Remove(key);
        return (entry.UserId, entry.Path);
    }

    private static string Key(string code) => "app-web:" + TokenService.Hash(code);
}
