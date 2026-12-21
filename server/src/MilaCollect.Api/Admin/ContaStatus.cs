using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MilaCollect.Api.Data;

namespace MilaCollect.Api.Admin;

/// <summary>
/// Bloqueio e sessões encerradas, conferidos a cada pedido com login (cookie do site e token do app).
/// Fica 1 minuto em memória para não consultar o banco a todo pedido; bloquear ou encerrar limpa na hora.
/// </summary>
public sealed class ContaStatus(IMemoryCache cache, IServiceScopeFactory scopes)
{
    public sealed record Estado(bool Bloqueada, DateTime? SessoesEncerradasEm);

    private static readonly TimeSpan Duracao = TimeSpan.FromMinutes(1);
    private static string Key(Guid id) => "conta-status:" + id.ToString("N");

    public async Task<Estado?> GetAsync(Guid userId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(userId), out Estado? estado)) return estado;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        estado = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new Estado(u.BlockedAt != null, u.SessionsRevokedAt)).FirstOrDefaultAsync(ct);
        cache.Set(Key(userId), estado, Duracao);
        return estado;
    }

    public void Invalidate(Guid userId) => cache.Remove(Key(userId));

    /// <summary>A sessão emitida em <paramref name="emitidaEm"/> ainda vale? (conta existe, não está bloqueada e não foi encerrada depois)</summary>
    public static bool Vale(Estado? estado, DateTime? emitidaEm) =>
        estado is not null && !estado.Bloqueada &&
        (estado.SessoesEncerradasEm is not DateTime fim || (emitidaEm is DateTime e && e > fim));

    public const string MensagemBloqueada =
        "Esta conta foi bloqueada pela administração do MilaCollect. Se acha que é um engano, escreva para o contato da página Privacidade do site (milacollect.com/privacidade).";
}
