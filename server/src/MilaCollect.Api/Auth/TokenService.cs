using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MilaCollect.Api.Data;
using MilaCollect.Shared;

namespace MilaCollect.Api.Auth;

public class JwtOptions
{
    public const string Section = "Jwt";
    /// <summary>Chave de assinatura HS256 (mínimo 32 caracteres). Variável de ambiente Jwt__SigningKey.</summary>
    public string? SigningKey { get; set; }
    public string Issuer { get; set; } = "milacollect";
    public string Audience { get; set; } = "milacollect-app";
    public int AccessTokenMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 60;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(SigningKey) && SigningKey.Length >= 32;

    public SymmetricSecurityKey Key() => new(Encoding.UTF8.GetBytes(SigningKey!));
}

public enum RefreshFailure { None, Invalid, Expired, Reused, Blocked }

/// <summary>Emite access tokens (JWT) e gira refresh tokens (só o hash vai para o banco).</summary>
public class TokenService(AppDbContext db, IOptions<JwtOptions> options, TimeProvider clock)
{
    private readonly JwtOptions _opt = options.Value;

    public async Task<TokenResponse> IssueAsync(User user, string? client, Guid? familyId = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (raw, entity) = NewRefreshToken(user.Id, familyId ?? Guid.NewGuid(), now, client);
        db.RefreshTokens.Add(entity);
        await db.SaveChangesAsync(ct);
        return new TokenResponse(CreateAccessToken(user, now), _opt.AccessTokenMinutes * 60, raw, _opt.RefreshTokenDays * 86400);
    }

    /// <summary>Troca um refresh token por um par novo. Reuso de um token já trocado revoga a sessão inteira.</summary>
    public async Task<(TokenResponse? Tokens, RefreshFailure Failure)> RefreshAsync(string rawToken, string? client, CancellationToken ct = default,
        Action<User>? touch = null)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return (null, RefreshFailure.Invalid);
        var now = clock.GetUtcNow().UtcDateTime;
        var hash = Hash(rawToken);
        var token = await db.RefreshTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token?.User is null) return (null, RefreshFailure.Invalid);
        // Conta bloqueada (os tokens também foram revogados no bloqueio): a mensagem é a do bloqueio.
        if (token.User.BlockedAt is not null) return (null, RefreshFailure.Blocked);

        if (token.RevokedAt is not null)
        {
            // Possível roubo: alguém usou um token que já tinha sido trocado. Derruba a família toda.
            await db.RefreshTokens.Where(t => t.FamilyId == token.FamilyId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            return (null, RefreshFailure.Reused);
        }
        if (token.ExpiresAt <= now) return (null, RefreshFailure.Expired);

        var (raw, next) = NewRefreshToken(token.UserId, token.FamilyId, now, client ?? token.Client);
        token.RevokedAt = now;
        token.ReplacedById = next.Id;
        db.RefreshTokens.Add(next);
        token.User.LastLoginAt = now;
        touch?.Invoke(token.User);
        await db.SaveChangesAsync(ct);

        return (new TokenResponse(CreateAccessToken(token.User, now), _opt.AccessTokenMinutes * 60, raw, _opt.RefreshTokenDays * 86400),
            RefreshFailure.None);
    }

    /// <summary>Encerra a sessão (família) do refresh token informado.</summary>
    public async Task RevokeAsync(string rawToken, CancellationToken ct = default)
    {
        var hash = Hash(rawToken);
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is null) return;
        var now = clock.GetUtcNow().UtcDateTime;
        await db.RefreshTokens.Where(t => t.FamilyId == token.FamilyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    private string CreateAccessToken(User user, DateTime now)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Name, user.Name),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };
        var jwt = new JwtSecurityToken(
            issuer: _opt.Issuer,
            audience: _opt.Audience,
            claims: claims,
            notBefore: now,
            expires: now.AddMinutes(_opt.AccessTokenMinutes),
            signingCredentials: new SigningCredentials(_opt.Key(), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private (string Raw, RefreshToken Entity) NewRefreshToken(Guid userId, Guid familyId, DateTime now, string? client)
    {
        var raw = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        return (raw, new RefreshToken
        {
            UserId = userId,
            FamilyId = familyId,
            TokenHash = Hash(raw),
            CreatedAt = now,
            ExpiresAt = now.AddDays(_opt.RefreshTokenDays),
            Client = client is { Length: > 200 } ? client[..200] : client
        });
    }

    public static string Hash(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
}
