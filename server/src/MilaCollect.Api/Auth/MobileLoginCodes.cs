using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;

namespace MilaCollect.Api.Auth;

/// <summary>
/// Login do app com código de uso único + PKCE. O app gera um segredo (code_verifier), manda só o hash dele
/// (code_challenge) ao abrir o login, e no fim recebe pela URL milacollect:// apenas um código curto. Os tokens só
/// saem em POST /api/auth/troca, para quem apresentar o código E o segredo. Outro app que capture a URL fica só
/// com o código, que sozinho não vale nada.
/// Os códigos ficam na memória do processo (2 minutos): o site roda num container só.
/// </summary>
public sealed class MobileLoginCodes(IMemoryCache cache)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    private sealed record Entry(Guid UserId, string Challenge);

    /// <summary>code_challenge válido (S256: base64url de 32 bytes = 43 caracteres).</summary>
    public static bool IsValidChallenge(string? challenge) =>
        challenge is { Length: 43 } && challenge.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public string Issue(Guid userId, string challenge)
    {
        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        cache.Set(Key(code), new Entry(userId, challenge), Lifetime);
        return code;
    }

    /// <summary>Usa o código (uma vez só) e devolve o usuário, se o segredo confere.</summary>
    public Guid? Redeem(string? code, string? verifier)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 100 || string.IsNullOrWhiteSpace(verifier)
            || verifier.Length is < 43 or > 128)
            return null;
        var key = Key(code);
        if (!cache.TryGetValue(key, out Entry? entry) || entry is null) return null;
        cache.Remove(key); // uso único, mesmo se o segredo estiver errado
        var expected = Encoding.ASCII.GetBytes(entry.Challenge);
        var actual = Encoding.ASCII.GetBytes(ChallengeFor(verifier));
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? entry.UserId : null;
    }

    public static string ChallengeFor(string verifier) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Key(string code) => "mobile-login:" + TokenService.Hash(code);
}
