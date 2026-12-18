using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Models;
using MilaCollect.Services;
using MilaCollect.Shared;

namespace MilaCollect.Api.Dashboard;

/// <summary>Painel carregado: a pesquisa, o papel de quem vê e os números.</summary>
public sealed record DashboardView(Form Form, FormRole Role, FormDefinition Definition, DashboardData Data, DateTime LoadedAtUtc);

/// <summary>Painel em tempo real de uma pesquisa (só dono e editores).</summary>
public sealed class DashboardService(FormService forms, TimeProvider? clock = null)
{
    private AppDbContext Db => forms.Db;

    public const string ForbiddenMessage = "Só o dono e os editores veem o painel desta pesquisa.";

    /// <summary>
    /// Lê as respostas da pesquisa uma vez e calcula tudo em memória. 404 se não existe, 403 para quem não participa
    /// ou é entrevistador.
    /// </summary>
    public async Task<DashboardView> LoadAsync(Guid formId, Guid userId, DashboardFilter filter, CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, ct: ct);
        if (!FormService.CanSeeAll(role)) throw FormException.Forbidden(ForbiddenMessage);

        var versions = await Db.FormVersions.Where(v => v.FormId == formId).OrderBy(v => v.Version)
            .Select(v => new { v.Version, v.DefinitionJson }).ToListAsync(ct);
        if (versions.Count == 0) throw FormException.NotFound("Esta pesquisa ainda não foi publicada: o painel aparece depois da primeira versão.");
        var parsed = versions.Select(v => (v.Version, Def: FormService.ParseDefinition(v.DefinitionJson))).Where(v => v.Def is not null).ToList();
        var def = parsed.LastOrDefault().Def ?? throw FormException.NotFound("Questionário da pesquisa ilegível.");
        var versionQuestions = parsed.ToDictionary(v => v.Version, v => v.Def!.AllQuestions().Select(q => q.Id).ToHashSet());

        var raw = await Db.Responses.Where(r => r.FormId == formId)
            .Select(r => new { r.ResponseUid, r.CreatedAt, r.DeviceName, r.Source, r.RespondentName, r.FormVersion, r.Refused, r.AnswersJson })
            .ToListAsync(ct);
        var rows = raw.Select(r => new DashboardRow(r.ResponseUid, r.CreatedAt,
            r.Source == ResponseSource.Link ? "link" : r.DeviceName ?? "",
            r.Source == ResponseSource.Link ? "(respondeu pelo link)" : string.IsNullOrWhiteSpace(r.RespondentName) ? "Visitante" : r.RespondentName,
            r.FormVersion, r.Refused, ExportCore.ParseAnswers(r.AnswersJson)));

        var uploaded = (await Db.MediaFiles.Where(m => m.Response!.FormId == formId && m.UploadedAt != null)
                .Select(m => new { m.Response!.ResponseUid, m.FileName }).ToListAsync(ct))
            .Select(m => $"{m.ResponseUid}/{m.FileName}").ToHashSet();

        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var data = DashboardBuilder.Build(def, versionQuestions, rows, filter, ResponseService.Zone, now, uploaded);
        return new DashboardView(form, role!.Value, def, data, now);
    }
}
