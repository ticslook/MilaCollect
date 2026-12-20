using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Models;
using MilaCollect.Services;
using MilaCollect.Shared;

namespace MilaCollect.Api.Forms;

/// <summary>Filtros do painel (período em horário de Brasília, entrevistador e origem).</summary>
public sealed record ResponseFilter(DateOnly? From = null, DateOnly? To = null, string? Interviewer = null, ResponseSource? Source = null);

/// <summary>Arquivo pronto para baixar.</summary>
public sealed record ExportFile(byte[] Content, string FileName, string ContentType);

/// <summary>Respostas no painel e exportação (mesmo formato do app, via ExportCore).</summary>
public sealed class ResponseService(FormService forms)
{
    /// <summary>Fuso das pesquisas (Rondônia/Brasil): datas exibidas e filtros.</summary>
    public static readonly TimeZoneInfo Zone = FindZone();

    private AppDbContext Db => forms.Db;

    public static DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>Respostas que a pessoa pode ver: dono/editor = todas; entrevistador = só as próprias.</summary>
    public async Task<(Form Form, FormRole Role, IQueryable<Response> Query)> QueryAsync(Guid formId, Guid userId, ResponseFilter filter,
        CancellationToken ct = default)
    {
        var (form, role) = await forms.AccessAsync(formId, userId, ct: ct);
        var q = Db.Responses.Where(r => r.FormId == formId);
        if (!FormService.CanSeeAll(role)) q = q.Where(r => r.SubmittedById == userId);
        if (filter.From is DateOnly from)
        {
            var start = TimeZoneInfo.ConvertTimeToUtc(from.ToDateTime(TimeOnly.MinValue), Zone);
            q = q.Where(r => r.CreatedAt >= start);
        }
        if (filter.To is DateOnly to)
        {
            var end = TimeZoneInfo.ConvertTimeToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue), Zone);
            q = q.Where(r => r.CreatedAt < end);
        }
        if (!string.IsNullOrWhiteSpace(filter.Interviewer)) q = q.Where(r => r.RespondentName == filter.Interviewer);
        if (filter.Source is ResponseSource source) q = q.Where(r => r.Source == source);
        return (form, role!.Value, q);
    }

    public async Task<List<string>> InterviewersAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (_, _, q) = await QueryAsync(formId, userId, new(), ct);
        return await q.Where(r => r.RespondentName != "").Select(r => r.RespondentName).Distinct().OrderBy(n => n).ToListAsync(ct);
    }

    public async Task<(Form Form, FormRole Role, Response Response, FormDefinition? Definition)> GetAsync(Guid formId, Guid responseUid,
        Guid userId, CancellationToken ct = default)
    {
        var (form, role, q) = await QueryAsync(formId, userId, new(), ct);
        var response = await q.Include(r => r.Media).FirstOrDefaultAsync(r => r.ResponseUid == responseUid, ct)
                       ?? throw FormException.NotFound("Resposta não encontrada.");
        var version = await Db.FormVersions.Where(v => v.FormId == formId && v.Version <= Math.Max(1, response.FormVersion))
                          .OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct)
                      ?? await forms.CurrentVersionAsync(formId, ct);
        return (form, role, response, version is null ? null : FormService.ParseDefinition(version.DefinitionJson));
    }

    /// <summary>Arquivo de mídia que a pessoa pode ver (para o link de download).</summary>
    public async Task<MediaFile?> MediaAsync(Guid responseUid, string fileName, Guid userId, CancellationToken ct = default)
    {
        var media = await Db.MediaFiles.Include(m => m.Response)
            .FirstOrDefaultAsync(m => m.Response!.ResponseUid == responseUid && m.FileName == fileName, ct);
        if (media?.Response is null) return null;
        var role = await forms.RoleAsync(media.Response.FormId, userId, ct);
        if (FormService.CanSeeAll(role) || (role is not null && media.Response.SubmittedById == userId)) return media;
        return null;
    }

    public static string Status(Response r) => r.Refused ? "recusou participar" : "finalizada";

    public static string Interviewer(Response r) =>
        r.Source == ResponseSource.Link ? "(respondeu pelo link)" : string.IsNullOrWhiteSpace(r.RespondentName) ? "Visitante" : r.RespondentName;

    public static string Device(Response r) => r.Source == ResponseSource.Link ? "link" : r.DeviceName ?? "";

    /// <summary>
    /// Planilha igual à do app (abas Respostas, Dicionário, Listas, Sobre; ou CSVs num .zip). Fotos e áudios viram links
    /// para o site (abrem com login, conferindo o papel).
    /// </summary>
    public async Task<ExportFile> ExportAsync(Guid formId, Guid userId, ResponseFilter filter, bool csv, bool useLabels, string baseUrl,
        CancellationToken ct = default)
    {
        var (form, role, q) = await QueryAsync(formId, userId, filter, ct);
        if (!FormService.CanSeeAll(role)) throw FormException.Forbidden("Só o dono e os editores exportam as respostas.");
        var def = await forms.DefinitionAsync(formId, ct) ?? throw FormException.NotFound("Esta pesquisa ainda não tem questionário.");

        var responses = await q.OrderBy(r => r.CreatedAt).ToListAsync(ct);
        var rows = responses.Select(r => new ExportRow(r.ResponseUid.ToString(), ToLocal(r.CreatedAt), Interviewer(r), Device(r), Status(r),
            Math.Max(1, r.FormVersion), ExportCore.ParseAnswers(r.AnswersJson))).ToList();
        var site = baseUrl.TrimEnd('/');
        string MediaLink(ExportRow row, string file) => $"{site}/midia/{row.Id}/{Uri.EscapeDataString(file)}";

        var columns = ExportCore.BuildColumns(def, rows, useLabels, xlsx: !csv, MediaLink);
        var data = ExportCore.BuildData(columns, rows);
        var now = ToLocal(DateTime.UtcNow);
        var baseName = ExportCore.BaseName(def, now);

        if (!csv)
        {
            var about = ExportCore.BuildAbout(def, responses.Count, responses.Count(r => !r.Refused), responses.Count(r => r.Refused), 0,
                useLabels, "Links para o site do MilaCollect (abrem com login de quem tem acesso à pesquisa)",
                $"MilaCollect (site) {Api.ApiSetup.Version}", now);
            about.Insert(about.Count - 1, new() { ["Campo"] = "Origem", ["Valor"] = "Coluna \"aparelho\": nome do aparelho ou \"link\" (respondeu pelo navegador)" });
            var sheets = ExportCore.BuildSheets(columns, data, def, about);
            using var ms = new MemoryStream();
            await MiniExcelLibs.MiniExcel.SaveAsAsync(ms, sheets, excelType: MiniExcelLibs.ExcelType.XLSX, cancellationToken: ct);
            XlsxHeaderColors.Apply(ms, "Respostas", ExportCore.CollectionColumnCount(columns));
            return new ExportFile(ms.ToArray(), baseName + ".xlsx", ExportCore.XlsxContentType);
        }

        // CSV: respostas + dicionário (+ listas) num .zip, como os arquivos que o app gera.
        var utf8 = new UTF8Encoding(true);
        using var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string content)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var w = new StreamWriter(entry.Open(), utf8);
                w.Write(content);
            }
            Add(baseName + ".csv", ExportCore.ToCsv(columns.Select(c => c.Header).ToList(), data));
            Add(baseName + "_dicionario.csv", ExportCore.ToCsv(ExportCore.DictionaryColumns, ExportCore.BuildDictionary(def)));
            var lists = ExportCore.BuildLists(def);
            if (lists.Count > 0) Add(baseName + "_listas.csv", ExportCore.ToCsv(ExportCore.ListColumns, lists));
        }
        return new ExportFile(zipStream.ToArray(), baseName + "_csv.zip", "application/zip");
    }

    private static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { "America/Porto_Velho", "SA Western Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
        return TimeZoneInfo.CreateCustomTimeZone("UTC-4", TimeSpan.FromHours(-4), "UTC-4", "UTC-4");
    }
}
