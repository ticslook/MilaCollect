using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Dashboard;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Shared;

namespace MilaCollect.Api.Admin;

/// <summary>
/// Administração global do site (página /admin): só para as contas cujo e-mail está em Admin__Emails
/// (separados por vírgula ou ponto e vírgula). Sem a variável, ninguém é administrador.
/// Por enquanto só leitura: totais, cadastros e respostas por dia, usuários e pesquisas.
/// </summary>
public sealed class AdminService(AppDbContext db, IConfiguration config)
{
    public const string ConfigKey = "Admin:Emails";

    public static bool IsAdmin(string? email, IConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var lista = config[ConfigKey];
        if (string.IsNullOrWhiteSpace(lista)) return false;
        return lista.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(e => string.Equals(e, email.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public bool IsAdmin(User? user) => IsAdmin(user?.Email, config);

    public sealed record Totais(
        int Usuarios, int UsuariosNovos7d, int UsuariosAtivos7d,
        int Pesquisas, int PesquisasNaLixeira, int PesquisasPublicas,
        int Respostas, int Respostas7d, int RespostasApp, int RespostasLink, int Recusas,
        int Arquivos, long BytesMidia, int LinksAbertos, int Equipes);

    public sealed record UsuarioLinha(Guid Id, string Nome, string Email, DateTime Cadastro, DateTime UltimoAcesso,
        int Pesquisas, int EquipesComoMembro, int Respostas, long BytesMidia);

    public sealed record PesquisaLinha(Guid Id, string Titulo, string Codigo, string Dono, string DonoEmail, int Versao,
        bool Publica, bool NaLixeira, int Membros, int Respostas, DateTime? UltimaResposta, string? LinkSlug, bool LinkAberto,
        DateTime Criada, DateTime Atualizada);

    public sealed record Visao(Totais Totais, IReadOnlyList<DashboardBar> CadastrosPorDia, IReadOnlyList<DashboardBar> RespostasPorDia,
        IReadOnlyList<UsuarioLinha> Usuarios, IReadOnlyList<PesquisaLinha> Pesquisas, DateTime GeradoEm);

    public async Task<Visao> CarregarAsync(CancellationToken ct)
    {
        var agora = DateTime.UtcNow;
        var semana = agora.AddDays(-7);

        // Tudo, inclusive a lixeira (o filtro global esconde as pesquisas apagadas).
        var forms = await db.Forms.IgnoreQueryFilters().AsNoTracking()
            .Select(f => new { f.Id, f.Title, f.Code, f.OwnerId, f.CurrentVersion, f.Visibility, f.DeletedAt, f.CreatedAt, f.UpdatedAt })
            .ToListAsync(ct);
        var users = await db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.Name, u.Email, u.CreatedAt, u.LastLoginAt }).ToListAsync(ct);
        var porForm = await db.Responses.IgnoreQueryFilters().AsNoTracking()
            .GroupBy(r => r.FormId)
            .Select(g => new { FormId = g.Key, Total = g.Count(), Ultima = g.Max(r => (DateTime?)r.ReceivedAt) })
            .ToListAsync(ct);
        var midiaPorForm = await db.MediaFiles.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.UploadedAt != null)
            .GroupBy(m => m.Response!.FormId)
            .Select(g => new { FormId = g.Key, Arquivos = g.Count(), Bytes = g.Sum(m => m.SizeBytes) })
            .ToListAsync(ct);
        var membros = await db.FormMembers.IgnoreQueryFilters().AsNoTracking()
            .Select(m => new { m.FormId, m.UserId }).ToListAsync(ct);
        var links = await db.PublicLinks.IgnoreQueryFilters().AsNoTracking()
            .Select(l => new { l.FormId, l.Slug, l.IsOpen, l.ClosesAt }).ToListAsync(ct);

        var respostas7d = await db.Responses.IgnoreQueryFilters().CountAsync(r => r.ReceivedAt >= semana, ct);
        var app = await db.Responses.IgnoreQueryFilters().CountAsync(r => r.Source == ResponseSource.App, ct);
        var link = await db.Responses.IgnoreQueryFilters().CountAsync(r => r.Source == ResponseSource.Link, ct);
        var recusas = await db.Responses.IgnoreQueryFilters().CountAsync(r => r.Refused, ct);

        var respostasPorForm = porForm.ToDictionary(x => x.FormId);
        var midia = midiaPorForm.ToDictionary(x => x.FormId);
        var linkPorForm = links.GroupBy(l => l.FormId).ToDictionary(g => g.Key, g => g.First());
        var membrosPorForm = membros.GroupBy(m => m.FormId).ToDictionary(g => g.Key, g => g.Count());
        bool LinkAberto(Guid formId) => linkPorForm.TryGetValue(formId, out var l) && l.IsOpen && (l.ClosesAt is null || l.ClosesAt > agora);

        var totais = new Totais(
            users.Count, users.Count(u => u.CreatedAt >= semana), users.Count(u => u.LastLoginAt >= semana),
            forms.Count(f => f.DeletedAt is null), forms.Count(f => f.DeletedAt is not null),
            forms.Count(f => f.DeletedAt is null && f.Visibility == FormVisibility.Public),
            porForm.Sum(x => x.Total), respostas7d, app, link, recusas,
            midiaPorForm.Sum(x => x.Arquivos), midiaPorForm.Sum(x => x.Bytes),
            forms.Count(f => f.DeletedAt is null && LinkAberto(f.Id)),
            forms.Count(f => f.DeletedAt is null && membrosPorForm.GetValueOrDefault(f.Id) > 0));

        var nomes = users.ToDictionary(u => u.Id);
        var usuarios = users
            .Select(u =>
            {
                var meus = forms.Where(f => f.OwnerId == u.Id && f.DeletedAt is null).Select(f => f.Id).ToList();
                return new UsuarioLinha(u.Id, u.Name, u.Email, u.CreatedAt, u.LastLoginAt, meus.Count,
                    membros.Count(m => m.UserId == u.Id),
                    meus.Sum(id => respostasPorForm.TryGetValue(id, out var r) ? r.Total : 0),
                    meus.Sum(id => midia.TryGetValue(id, out var m) ? m.Bytes : 0));
            })
            .OrderByDescending(u => u.Cadastro).ToList();

        var pesquisas = forms
            .Select(f =>
            {
                nomes.TryGetValue(f.OwnerId, out var dono);
                respostasPorForm.TryGetValue(f.Id, out var r);
                linkPorForm.TryGetValue(f.Id, out var l);
                return new PesquisaLinha(f.Id, string.IsNullOrWhiteSpace(f.Title) ? "Sem título" : f.Title, f.Code,
                    dono?.Name ?? "—", dono?.Email ?? "", f.CurrentVersion, f.Visibility == FormVisibility.Public,
                    f.DeletedAt is not null, membrosPorForm.GetValueOrDefault(f.Id), r?.Total ?? 0, r?.Ultima, l?.Slug,
                    LinkAberto(f.Id), f.CreatedAt, f.UpdatedAt);
            })
            .OrderBy(p => p.NaLixeira).ThenByDescending(p => p.UltimaResposta ?? p.Atualizada).ToList();

        // Últimos 30 dias, no fuso de Rondônia.
        var hoje = DateOnly.FromDateTime(ResponseService.ToLocal(agora));
        var inicio = agora.AddDays(-32);
        var datasRespostas = await db.Responses.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.ReceivedAt >= inicio).Select(r => r.ReceivedAt).ToListAsync(ct);
        return new Visao(totais,
            PorDia(users.Select(u => u.CreatedAt), hoje), PorDia(datasRespostas, hoje),
            usuarios, pesquisas, agora);
    }

    private static List<DashboardBar> PorDia(IEnumerable<DateTime> datasUtc, DateOnly hoje)
    {
        var contagem = datasUtc.GroupBy(d => DateOnly.FromDateTime(ResponseService.ToLocal(d))).ToDictionary(g => g.Key, g => g.Count());
        var dias = Enumerable.Range(0, 30).Select(i => hoje.AddDays(i - 29)).ToList();
        var max = Math.Max(1, dias.Max(d => contagem.GetValueOrDefault(d)));
        return dias.Select(d => new DashboardBar(d.ToString("dd/MM"), contagem.GetValueOrDefault(d), 100.0 * contagem.GetValueOrDefault(d) / max)).ToList();
    }
}
