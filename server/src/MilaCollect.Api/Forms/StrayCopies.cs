using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;

namespace MilaCollect.Api.Forms;

/// <summary>
/// Reparo das "cópias automáticas": até a versão 1.4 do servidor, quem baixava uma pesquisa pública (ou de que ainda não
/// era da equipe) e sincronizava ganhava, sem saber, uma pesquisa nova na própria conta com o mesmo id do app. As
/// respostas ficavam lá, fora da original. Aqui elas voltam para a original (o ResponseUid não muda, então nada
/// duplica e rodar de novo não faz nada) e a cópia que fica vazia é apagada.
/// Cópia feita por "Duplicar" no app tem outro id e nunca entra aqui.
/// </summary>
public static class StrayCopies
{
    /// <param name="DeleteCopy">A cópia só tem respostas desta pessoa (ou nenhuma): depois de mover, fica vazia e é apagada.
    /// Se recebeu respostas de outras pessoas (ex.: pelo link dela), fica, só sem as desta pessoa.</param>
    public sealed record Move(Guid CopyId, string CopyTitle, Guid OwnerId, Guid TargetId, string TargetTitle, int Responses, bool DeleteCopy);

    /// <summary>
    /// Cópias de <paramref name="userId"/> que pertencem a <paramref name="target"/>: da conta dele, com o mesmo id do app,
    /// criadas depois da original e sem mais ninguém na equipe.
    /// </summary>
    public static async Task<List<Move>> FindAsync(AppDbContext db, Guid userId, Form target, CancellationToken ct = default)
    {
        if (target.OwnerId == userId) return new();
        var copies = await db.Forms
            .Where(f => f.OwnerId == userId && f.Id != target.Id && f.ClientFormId == target.ClientFormId && f.CreatedAt >= target.CreatedAt
                        && !db.FormMembers.Any(m => m.FormId == f.Id && m.UserId != userId))
            .Select(f => new { f.Id, f.Title })
            .ToListAsync(ct);
        var moves = new List<Move>();
        foreach (var c in copies)
        {
            int mine = await db.Responses.CountAsync(r => r.FormId == c.Id && r.SubmittedById == userId, ct);
            bool onlyMine = !await db.Responses.AnyAsync(r => r.FormId == c.Id && r.SubmittedById != userId, ct);
            if (mine > 0 || onlyMine) moves.Add(new Move(c.Id, c.Title, userId, target.Id, target.Title, mine, onlyMine));
        }
        return moves;
    }

    /// <summary>Move as respostas e apaga a cópia vazia. Chama SaveChanges.</summary>
    public static async Task<int> ApplyAsync(AppDbContext db, IEnumerable<Move> moves, CancellationToken ct = default)
    {
        int moved = 0;
        foreach (var m in moves)
        {
            var responses = await db.Responses
                .Where(r => r.FormId == m.CopyId && r.SubmittedById == m.OwnerId)
                .ToListAsync(ct);
            var already = await db.Responses.Where(r => r.FormId == m.TargetId).Select(r => r.ResponseUid).ToListAsync(ct);
            var existing = already.ToHashSet();
            foreach (var r in responses)
            {
                if (existing.Contains(r.ResponseUid)) continue; // ResponseUid é único; só por segurança
                r.FormId = m.TargetId;
                moved++;
            }
            // A mídia continua no mesmo objeto do B2 (ObjectKey guardado em cada arquivo), não precisa copiar.
            await db.SaveChangesAsync(ct);
            if (m.DeleteCopy && !await db.Responses.AnyAsync(r => r.FormId == m.CopyId, ct))
            {
                var copy = await db.Forms.FirstOrDefaultAsync(f => f.Id == m.CopyId, ct);
                if (copy is not null)
                {
                    db.Forms.Remove(copy); // versões, equipe e convites vão junto (cascata)
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        return moved;
    }

    /// <summary>
    /// Na subida do servidor: cópias de quem hoje é da equipe da original (caso do entrevistador convidado depois de já
    /// ter sincronizado). "Reparo:CopiasAutomaticas" = "aplicar" move; qualquer outro valor só registra no log o que moveria.
    /// Quem não é da equipe de uma pesquisa pública é reparado na próxima sincronização dela (ver SyncEndpoints).
    /// </summary>
    public static async Task RunAtStartupAsync(AppDbContext db, ILogger logger, bool apply, CancellationToken ct = default)
    {
        var pairs = await (
            from member in db.FormMembers
            where member.Role != Shared.FormRole.Owner
            join target in db.Forms on member.FormId equals target.Id
            join copy in db.Forms on new { member.UserId, target.ClientFormId } equals new { UserId = copy.OwnerId, copy.ClientFormId }
            where copy.Id != target.Id
            select new { member.UserId, target.Id }).Distinct().ToListAsync(ct);
        var all = new List<Move>();
        foreach (var p in pairs)
        {
            var target = await db.Forms.FirstAsync(f => f.Id == p.Id, ct);
            all.AddRange(await FindAsync(db, p.UserId, target, ct));
        }
        if (all.Count == 0) { logger.LogInformation("Reparo de cópias automáticas: nada a mover."); return; }
        foreach (var m in all)
            logger.LogWarning("Reparo de cópias automáticas ({Modo}): {N} resposta(s) da cópia {Copia} \"{TituloCopia}\" → original {Alvo} \"{TituloAlvo}\"; apagar cópia: {Apagar}",
                apply ? "aplicando" : "simulação", m.Responses, m.CopyId, m.CopyTitle, m.TargetId, m.TargetTitle, m.DeleteCopy);
        if (apply)
            logger.LogWarning("Reparo de cópias automáticas: {N} resposta(s) movida(s).", await ApplyAsync(db, all, ct));
    }
}
