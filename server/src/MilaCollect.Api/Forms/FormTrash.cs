using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Api.Storage;

namespace MilaCollect.Api.Forms;

/// <summary>
/// Lixeira das pesquisas: só o dono move para a lixeira (site ou app), restaura ou apaga de vez.
/// Na lixeira a pesquisa some de tudo (filtro global do AppDbContext) e a sincronização é recusada com
/// <see cref="DeletedMessage"/>. Depois de <see cref="RetentionDays"/> dias ela é apagada de vez, com as fotos e áudios do B2.
/// </summary>
public sealed class FormTrash(AppDbContext db, IMediaStorage storage, ILogger<FormTrash> log)
{
    public const int RetentionDays = 30;

    public const string DeletedMessage =
        "Esta pesquisa foi apagada no site por quem a criou. As respostas continuam guardadas neste aparelho " +
        "(exporte ou transfira se precisar). Quem criou pode restaurá-la pela lixeira do site em até 30 dias.";

    public static FormException DeletedError() => new("pesquisa_apagada", DeletedMessage, StatusCodes.Status410Gone);

    public sealed record TrashItem(Guid Id, string Title, DateTime DeletedAt, DateTime PurgeAt, int ResponseCount);

    /// <summary>Move para a lixeira (só o dono).</summary>
    public async Task MoveToTrashAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var form = await OwnFormAsync(formId, userId, ct);
        if (form.DeletedAt is not null) return;
        form.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task RestoreAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var form = await OwnFormAsync(formId, userId, ct);
        if (form.DeletedAt is null) return;
        form.DeletedAt = null;
        form.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Apaga de vez uma pesquisa que está na lixeira (com respostas e mídia).</summary>
    public async Task PurgeAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var form = await OwnFormAsync(formId, userId, ct);
        if (form.DeletedAt is null)
            throw new FormException("fora_da_lixeira", "Mova a pesquisa para a lixeira antes de apagar de vez.");
        await DeleteForeverAsync([form.Id], ct);
    }

    public async Task<List<TrashItem>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.Forms.IgnoreQueryFilters()
            .Where(f => f.OwnerId == userId && f.DeletedAt != null)
            .OrderByDescending(f => f.DeletedAt)
            .Select(f => new { f.Id, f.Title, DeletedAt = f.DeletedAt!.Value, Count = db.Responses.Count(r => r.FormId == f.Id) })
            .ToListAsync(ct);
        return rows.Select(r => new TrashItem(r.Id, r.Title, r.DeletedAt, r.DeletedAt.AddDays(RetentionDays), r.Count)).ToList();
    }

    /// <summary>Apaga de vez as que passaram do prazo. Devolve quantas.</summary>
    public async Task<int> PurgeExpiredAsync(DateTime now, CancellationToken ct = default)
    {
        var limit = now.AddDays(-RetentionDays);
        var ids = await db.Forms.IgnoreQueryFilters()
            .Where(f => f.DeletedAt != null && f.DeletedAt < limit).Select(f => f.Id).Take(50).ToListAsync(ct);
        if (ids.Count > 0) await DeleteForeverAsync(ids, ct);
        return ids.Count;
    }

    private async Task<Form> OwnFormAsync(Guid formId, Guid userId, CancellationToken ct)
    {
        var form = await db.Forms.IgnoreQueryFilters().FirstOrDefaultAsync(f => f.Id == formId, ct) ?? throw FormException.NotFound();
        if (form.OwnerId != userId) throw FormException.Forbidden("Só quem criou a pesquisa pode apagá-la ou restaurá-la.");
        return form;
    }

    private async Task DeleteForeverAsync(List<Guid> formIds, CancellationToken ct)
    {
        var keys = await db.MediaFiles.Where(m => formIds.Contains(m.Response!.FormId)).Select(m => m.ObjectKey).ToListAsync(ct);
        if (keys.Count > 0 && !storage.IsConfigured)
            throw new FormException("armazenamento", "Não foi possível apagar as fotos e áudios agora. Tente mais tarde.",
                StatusCodes.Status503ServiceUnavailable);

        // Remove na mão (e não só pela cascata do banco) para valer também no banco em memória dos testes.
        db.MediaFiles.RemoveRange(await db.MediaFiles.Where(m => formIds.Contains(m.Response!.FormId)).ToListAsync(ct));
        db.Responses.RemoveRange(await db.Responses.Where(r => formIds.Contains(r.FormId)).ToListAsync(ct));
        db.FormVersions.RemoveRange(await db.FormVersions.IgnoreQueryFilters().Where(v => formIds.Contains(v.FormId)).ToListAsync(ct));
        db.FormMembers.RemoveRange(await db.FormMembers.IgnoreQueryFilters().Where(m => formIds.Contains(m.FormId)).ToListAsync(ct));
        db.Invites.RemoveRange(await db.Invites.IgnoreQueryFilters().Where(i => formIds.Contains(i.FormId)).ToListAsync(ct));
        db.PublicLinks.RemoveRange(await db.PublicLinks.IgnoreQueryFilters().Where(l => formIds.Contains(l.FormId)).ToListAsync(ct));
        db.Forms.RemoveRange(await db.Forms.IgnoreQueryFilters().Where(f => formIds.Contains(f.Id)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);

        try
        {
            if (keys.Count > 0) await storage.DeleteAsync(keys, ct);
        }
        catch (Exception ex)
        {
            // Os dados já saíram do banco; registra só a quantidade para limpeza manual.
            log.LogError(ex, "Falha ao apagar {Count} arquivos de mídia de pesquisas apagadas", keys.Count);
        }
    }
}

/// <summary>Uma vez por dia (e logo depois de iniciar) apaga de vez as pesquisas que passaram 30 dias na lixeira.</summary>
public sealed class FormTrashCleanup(IServiceScopeFactory scopes, ILogger<FormTrashCleanup> log, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), time, stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var trash = scope.ServiceProvider.GetRequiredService<FormTrash>();
                int total = 0, n;
                do { n = await trash.PurgeExpiredAsync(time.GetUtcNow().UtcDateTime, stoppingToken); total += n; } while (n == 50);
                if (total > 0) log.LogInformation("Lixeira: {Count} pesquisas apagadas de vez (mais de 30 dias)", total);
                // Registro de eventos da administração: guarda um ano.
                var eventos = await scope.ServiceProvider.GetRequiredService<MilaCollect.Api.Admin.EventLog>()
                    .PurgeOldAsync(time.GetUtcNow().UtcDateTime, stoppingToken);
                if (eventos > 0) log.LogInformation("Registro: {Count} eventos com mais de um ano apagados", eventos);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { log.LogError(ex, "Falha na limpeza da lixeira de pesquisas"); }
            try { await Task.Delay(TimeSpan.FromHours(24), time, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
