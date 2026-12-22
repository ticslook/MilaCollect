using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Dashboard;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Shared;

namespace MilaCollect.Api.Admin;

public sealed class AdminException(string message) : Exception(message);

/// <summary>
/// Administração global do site (/admin): só para as contas cujo e-mail está em Admin__Emails
/// (separados por vírgula ou ponto e vírgula). Sem a variável, ninguém é administrador.
/// Consultas sob demanda (nada ao vivo, para poupar o banco) e sem o conteúdo das respostas, fotos ou áudios.
/// Ações só reversíveis: bloquear/desbloquear conta, encerrar sessões, desativar/reativar link público e
/// restaurar pesquisa da lixeira. Nada é apagado por aqui.
/// </summary>
public sealed class AdminService(AppDbContext db, IConfiguration config, ContaStatus status, EventLog events, ILogger<AdminService> log)
{
    public const string ConfigKey = "Admin:Emails";
    public const int TamanhoPagina = 25;

    public static bool IsAdmin(string? email, IConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var lista = config[ConfigKey];
        if (string.IsNullOrWhiteSpace(lista)) return false;
        return lista.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(e => string.Equals(e, email.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public bool IsAdmin(User? user) => IsAdmin(user?.Email, config);

    public sealed record Pagina<T>(IReadOnlyList<T> Itens, int Total, int Numero)
    {
        public int Paginas => Math.Max(1, (Total + TamanhoPagina - 1) / TamanhoPagina);
    }

    private static int Normalizar(int pagina) => Math.Clamp(pagina, 1, 100_000);

    // ===================== Visão geral =====================

    public sealed record Totais(
        int Usuarios, int UsuariosNovos7d, int UsuariosAtivos7d, int Bloqueadas,
        int Pesquisas, int PesquisasPublicas, int PesquisasComEquipe, int PesquisasNaLixeira, int LinksAtivos,
        int Respostas, int RespostasHoje, int Respostas7d, int RespostasApp, int RespostasLink, int Recusas, int Aparelhos);

    public sealed record Visao(Totais Totais, IReadOnlyList<DashboardBar> CadastrosPorDia, IReadOnlyList<DashboardBar> RespostasPorDia,
        DateTime GeradoEm);

    public async Task<Visao> VisaoGeralAsync(CancellationToken ct)
    {
        var agora = DateTime.UtcNow;
        var semana = agora.AddDays(-7);
        var local = ResponseService.ToLocal(agora);
        var inicioHoje = agora - (local - local.Date);   // meia-noite de Rondônia, em UTC (sem horário de verão)
        var inicio30 = agora.AddDays(-32);

        var users = db.Users.AsNoTracking();
        var forms = db.Forms.IgnoreQueryFilters().AsNoTracking();
        var responses = db.Responses.IgnoreQueryFilters().AsNoTracking();

        var totais = new Totais(
            await users.CountAsync(ct),
            await users.CountAsync(u => u.CreatedAt >= semana, ct),
            await users.CountAsync(u => u.LastLoginAt >= semana, ct),
            await users.CountAsync(u => u.BlockedAt != null, ct),
            await forms.CountAsync(f => f.DeletedAt == null, ct),
            await forms.CountAsync(f => f.DeletedAt == null && f.Visibility == FormVisibility.Public, ct),
            // "Com equipe" = pelo menos uma pessoa além do dono (o dono também tem a linha dele em FormMembers).
            await forms.CountAsync(f => f.DeletedAt == null && db.FormMembers.Any(m => m.FormId == f.Id && m.UserId != f.OwnerId), ct),
            await forms.CountAsync(f => f.DeletedAt != null, ct),
            await forms.CountAsync(f => f.DeletedAt == null && db.PublicLinks.Any(l => l.FormId == f.Id && l.IsOpen && (l.ClosesAt == null || l.ClosesAt > agora)
                && (l.MaxResponses == null || db.Responses.Count(r => r.FormId == f.Id && r.Source == ResponseSource.Link) < l.MaxResponses)), ct),
            await responses.CountAsync(ct),
            await responses.CountAsync(r => r.ReceivedAt >= inicioHoje, ct),
            await responses.CountAsync(r => r.ReceivedAt >= semana, ct),
            await responses.CountAsync(r => r.Source == ResponseSource.App, ct),
            await responses.CountAsync(r => r.Source == ResponseSource.Link, ct),
            await responses.CountAsync(r => r.Refused, ct),
            await responses.Where(r => r.DeviceId != null).Select(r => r.DeviceId).Distinct().CountAsync(ct));

        var hoje = DateOnly.FromDateTime(local);
        var cadastros = await users.Where(u => u.CreatedAt >= inicio30).Select(u => u.CreatedAt).ToListAsync(ct);
        var recebidas = await responses.Where(r => r.ReceivedAt >= inicio30).Select(r => r.ReceivedAt).ToListAsync(ct);
        return new Visao(totais, PorDia(cadastros, hoje), PorDia(recebidas, hoje), agora);
    }

    private static List<DashboardBar> PorDia(IEnumerable<DateTime> datasUtc, DateOnly hoje)
    {
        var contagem = datasUtc.GroupBy(d => DateOnly.FromDateTime(ResponseService.ToLocal(d))).ToDictionary(g => g.Key, g => g.Count());
        var dias = Enumerable.Range(0, 30).Select(i => hoje.AddDays(i - 29)).ToList();
        var max = Math.Max(1, dias.Max(d => contagem.GetValueOrDefault(d)));
        return dias.Select(d => new DashboardBar(d.ToString("dd/MM"), contagem.GetValueOrDefault(d), 100.0 * contagem.GetValueOrDefault(d) / max)).ToList();
    }

    // ===================== Usuários =====================

    public sealed record UsuarioLinha(Guid Id, string Nome, string Email, DateTime Cadastro, DateTime UltimoAcesso,
        int Pesquisas, int Respostas, int Enviadas, string? AppVersao, DateTime? AppVistoEm, bool Bloqueada, bool Admin);

    public static readonly (string Valor, string Rotulo)[] OrdensUsuarios =
        [("recentes", "Cadastro mais recente"), ("acesso", "Último acesso"), ("nome", "Nome"), ("pesquisas", "Mais pesquisas"), ("respostas", "Mais respostas")];

    public async Task<Pagina<UsuarioLinha>> UsuariosAsync(string? busca, string? ordem, int pagina, CancellationToken ct)
    {
        pagina = Normalizar(pagina);
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(busca))
        {
            var t = busca.Trim().ToLower();
            query = query.Where(u => u.Name.ToLower().Contains(t) || u.Email.ToLower().Contains(t));
        }
        var total = await query.CountAsync(ct);
        var linhas = query.Select(u => new
        {
            u.Id, u.Name, u.Email, u.CreatedAt, u.LastLoginAt, u.AppVersion, u.AppSeenAt, u.BlockedAt,
            Pesquisas = db.Forms.Count(f => f.OwnerId == u.Id),
            Respostas = db.Responses.Count(r => r.Form!.OwnerId == u.Id),
            Enviadas = db.Responses.Count(r => r.SubmittedById == u.Id)
        });
        linhas = ordem switch
        {
            "acesso" => linhas.OrderByDescending(x => x.LastLoginAt),
            "nome" => linhas.OrderBy(x => x.Name),
            "pesquisas" => linhas.OrderByDescending(x => x.Pesquisas).ThenByDescending(x => x.CreatedAt),
            "respostas" => linhas.OrderByDescending(x => x.Respostas).ThenByDescending(x => x.CreatedAt),
            _ => linhas.OrderByDescending(x => x.CreatedAt)
        };
        var itens = await linhas.Skip((pagina - 1) * TamanhoPagina).Take(TamanhoPagina).ToListAsync(ct);
        return new Pagina<UsuarioLinha>(itens.Select(x => new UsuarioLinha(x.Id, x.Name, x.Email, x.CreatedAt, x.LastLoginAt,
            x.Pesquisas, x.Respostas, x.Enviadas, x.AppVersion, x.AppSeenAt, x.BlockedAt is not null, IsAdmin(x.Email, config))).ToList(),
            total, pagina);
    }

    // ===================== Pesquisas =====================

    public sealed record PesquisaLinha(Guid Id, string Titulo, string Codigo, string Dono, string DonoEmail, int Versao,
        bool Publica, bool NaLixeira, DateTime? ApagadaEm, int Membros, int Respostas, DateTime? UltimaResposta,
        string? LinkSlug, string LinkSituacao, bool LinkDesativado, DateTime Criada);

    public static readonly (string Valor, string Rotulo)[] FiltrosPesquisas =
        [("", "Todas"), ("ativas", "Ativas"), ("publicas", "Públicas"), ("link", "Com link público"), ("lixeira", "Na lixeira")];

    public static readonly (string Valor, string Rotulo)[] OrdensPesquisas =
        [("atividade", "Última resposta"), ("respostas", "Mais respostas"), ("recentes", "Criada mais recente"), ("titulo", "Título")];

    public async Task<Pagina<PesquisaLinha>> PesquisasAsync(string? busca, string? filtro, string? ordem, int pagina, CancellationToken ct)
    {
        pagina = Normalizar(pagina);
        var agora = DateTime.UtcNow;
        var query = db.Forms.IgnoreQueryFilters().AsNoTracking();
        query = filtro switch
        {
            "ativas" => query.Where(f => f.DeletedAt == null),
            "publicas" => query.Where(f => f.DeletedAt == null && f.Visibility == FormVisibility.Public),
            "link" => query.Where(f => db.PublicLinks.Any(l => l.FormId == f.Id)),
            "lixeira" => query.Where(f => f.DeletedAt != null),
            _ => query
        };
        if (!string.IsNullOrWhiteSpace(busca))
        {
            var t = busca.Trim().ToLower();
            query = query.Where(f => f.Title.ToLower().Contains(t) || f.Code.ToLower().Contains(t)
                || f.Owner!.Name.ToLower().Contains(t) || f.Owner.Email.ToLower().Contains(t));
        }
        var total = await query.CountAsync(ct);
        var linhas = query.Select(f => new
        {
            f.Id, f.Title, f.Code, f.CurrentVersion, f.Visibility, f.DeletedAt, f.CreatedAt,
            Dono = f.Owner!.Name, DonoEmail = f.Owner.Email,
            Respostas = db.Responses.Count(r => r.FormId == f.Id),
            Ultima = db.Responses.Where(r => r.FormId == f.Id).Max(r => (DateTime?)r.ReceivedAt),
            Membros = db.FormMembers.Count(m => m.FormId == f.Id && m.UserId != f.OwnerId),
            Link = db.PublicLinks.Where(l => l.FormId == f.Id).Select(l => new { l.Slug, l.IsOpen, l.ClosesAt, l.MaxResponses }).FirstOrDefault(),
            PeloLink = db.Responses.Count(r => r.FormId == f.Id && r.Source == ResponseSource.Link)
        });
        linhas = ordem switch
        {
            "respostas" => linhas.OrderByDescending(x => x.Respostas).ThenByDescending(x => x.CreatedAt),
            "recentes" => linhas.OrderByDescending(x => x.CreatedAt),
            "titulo" => linhas.OrderBy(x => x.Title),
            _ => linhas.OrderByDescending(x => x.Ultima ?? x.CreatedAt)
        };
        var itens = await linhas.Skip((pagina - 1) * TamanhoPagina).Take(TamanhoPagina).ToListAsync(ct);
        return new Pagina<PesquisaLinha>(itens.Select(x => new PesquisaLinha(x.Id, string.IsNullOrWhiteSpace(x.Title) ? "Sem título" : x.Title,
            x.Code, x.Dono, x.DonoEmail, x.CurrentVersion, x.Visibility == FormVisibility.Public, x.DeletedAt is not null, x.DeletedAt,
            x.Membros, x.Respostas, x.Ultima, x.Link?.Slug,
            x.Link is null ? "" : !x.Link.IsOpen ? "desativado" : x.Link.ClosesAt is DateTime c && c <= agora ? "encerrado (prazo)"
                : x.Link.MaxResponses is int max && x.PeloLink >= max ? "encerrado (limite de respostas)" : "ativo",
            x.Link is { IsOpen: false }, x.CreatedAt)).ToList(), total, pagina);
    }

    // ===================== Aplicativo =====================

    public sealed record VersaoLinha(string Versao, int Contas, int Ativas30d, DateTime? UltimoUso, bool Antiga);
    public sealed record ContaAntiga(string Nome, string Email, string Versao, DateTime? VistoEm);
    public sealed record AparelhoLinha(string Nome, string Conta, string Versao, int Respostas, DateTime UltimoEnvio, bool Antiga);
    public sealed record Aplicativo(IReadOnlyList<VersaoLinha> Versoes, IReadOnlyList<ContaAntiga> Antigas,
        IReadOnlyList<(string Versao, int Aparelhos)> AparelhosPorVersao, IReadOnlyList<AparelhoLinha> Aparelhos, int ContasSemDado);

    public const string AparelhoSemVersao = "não informada (até 1.5.4)";

    public async Task<Aplicativo> AplicativoAsync(CancellationToken ct)
    {
        var agora = DateTime.UtcNow;
        var contas = await db.Users.AsNoTracking().Where(u => u.AppVersion != null)
            .Select(u => new { u.Name, u.Email, u.AppVersion, u.AppSeenAt }).ToListAsync(ct);
        var semDado = await db.Users.CountAsync(u => u.AppVersion == null, ct);

        var versoes = contas.GroupBy(c => c.AppVersion!)
            .Select(g => new VersaoLinha(g.Key, g.Count(), g.Count(c => c.AppSeenAt >= agora.AddDays(-30)), g.Max(c => c.AppSeenAt), AppVersions.IsOld(g.Key)))
            .OrderByDescending(v => AppVersions.SortKey(v.Versao)).ToList();
        var antigas = contas.Where(c => AppVersions.IsOld(c.AppVersion))
            .Select(c => new ContaAntiga(c.Name, c.Email, c.AppVersion!, c.AppSeenAt))
            .OrderByDescending(c => c.VistoEm).ToList();

        var aparelhos = await db.Responses.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Source == ResponseSource.App && r.DeviceId != null)
            .GroupBy(r => r.DeviceId)
            .Select(g => new
            {
                Total = g.Count(),
                Ultima = g.Max(r => r.ReceivedAt),
                Nome = g.OrderByDescending(r => r.ReceivedAt).Select(r => r.DeviceName).FirstOrDefault(),
                Versao = g.OrderByDescending(r => r.ReceivedAt).Select(r => r.AppVersion).FirstOrDefault(),
                Conta = g.OrderByDescending(r => r.ReceivedAt).Select(r => r.SubmittedById).FirstOrDefault()
            })
            .OrderByDescending(x => x.Ultima).Take(300).ToListAsync(ct);
        var ids = aparelhos.Where(a => a.Conta != null).Select(a => a.Conta!.Value).Distinct().ToList();
        var nomes = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        var linhas = aparelhos.Select(a => new AparelhoLinha(string.IsNullOrWhiteSpace(a.Nome) ? "Aparelho sem nome" : a.Nome!,
            a.Conta is Guid c && nomes.TryGetValue(c, out var n) ? n : "—", a.Versao ?? AparelhoSemVersao, a.Total, a.Ultima,
            AppVersions.IsOld(a.Versao))).ToList();
        var porVersao = linhas.GroupBy(l => l.Versao).Select(g => (g.Key, g.Count()))
            .OrderByDescending(x => x.Key == AparelhoSemVersao ? new Version(1, 5, 4, 0) : AppVersions.SortKey(x.Key)).ToList();
        return new Aplicativo(versoes, antigas, porVersao, linhas, semDado);
    }

    // ===================== Armazenamento =====================

    public sealed class TabelaTamanho
    {
        public string Nome { get; set; } = "";
        public long Bytes { get; set; }
    }

    public sealed record PesquisaMidia(string Titulo, string Dono, int Arquivos, long Bytes);

    public sealed record Armazenamento(long? BancoBytes, long BancoLimite, IReadOnlyList<TabelaTamanho> Tabelas,
        long MidiaBytes, long MidiaLimite, int Fotos, long FotosBytes, int Audios, long AudiosBytes, int Pendentes,
        IReadOnlyList<PesquisaMidia> MaioresPesquisas);

    public async Task<Armazenamento> ArmazenamentoAsync(CancellationToken ct)
    {
        long? banco = null;
        var tabelas = new List<TabelaTamanho>();
        if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                banco = await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct);
                tabelas = await db.Database.SqlQueryRaw<TabelaTamanho>(
                    "SELECT relname::text AS \"Nome\", pg_total_relation_size(relid) AS \"Bytes\" FROM pg_catalog.pg_statio_user_tables ORDER BY 2 DESC LIMIT 10")
                    .ToListAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Não foi possível ler o tamanho do banco.");
            }
        }

        var midia = db.MediaFiles.IgnoreQueryFilters().AsNoTracking();
        var enviados = midia.Where(m => m.UploadedAt != null);
        var fotos = enviados.Where(m => m.ContentType.StartsWith("image/"));
        var audios = enviados.Where(m => !m.ContentType.StartsWith("image/"));
        var porPesquisa = await enviados.GroupBy(m => m.Response!.FormId)
            .Select(g => new { FormId = g.Key, Arquivos = g.Count(), Bytes = g.Sum(m => m.SizeBytes) })
            .OrderByDescending(x => x.Bytes).Take(10).ToListAsync(ct);
        var formIds = porPesquisa.Select(p => p.FormId).ToList();
        var titulos = await db.Forms.IgnoreQueryFilters().AsNoTracking().Where(f => formIds.Contains(f.Id))
            .Select(f => new { f.Id, f.Title, Dono = f.Owner!.Name }).ToDictionaryAsync(f => f.Id, ct);

        return new Armazenamento(banco, config.GetValue("Admin:LimiteBancoMb", 512L) * 1024 * 1024, tabelas,
            await enviados.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0, config.GetValue("Admin:LimiteMidiaGb", 10L) * 1024 * 1024 * 1024,
            await fotos.CountAsync(ct), await fotos.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0,
            await audios.CountAsync(ct), await audios.SumAsync(m => (long?)m.SizeBytes, ct) ?? 0,
            await midia.CountAsync(m => m.UploadedAt == null, ct),
            porPesquisa.Select(p => titulos.TryGetValue(p.FormId, out var f)
                ? new PesquisaMidia(f.Title, f.Dono, p.Arquivos, p.Bytes)
                : new PesquisaMidia("Pesquisa removida", "—", p.Arquivos, p.Bytes)).ToList());
    }

    // ===================== Registro de eventos =====================

    public sealed record EventoLinha(DateTime Em, string Kind, string Tipo, string? Autor, string? Alvo, string? Detalhe);

    public static readonly (string Valor, string Rotulo)[] FiltrosEventos =
        [("", "Todos"), ("logins", "Logins"), ("admin", "Ações da administração")];

    public async Task<Pagina<EventoLinha>> EventosAsync(string? filtro, int pagina, CancellationToken ct)
    {
        pagina = Normalizar(pagina);
        var query = db.AdminEvents.AsNoTracking();
        query = filtro switch
        {
            "logins" => query.Where(e => AdminEventKinds.Logins.Contains(e.Kind)),
            "admin" => query.Where(e => !AdminEventKinds.Logins.Contains(e.Kind)),
            _ => query
        };
        var total = await query.CountAsync(ct);
        var itens = await query.OrderByDescending(e => e.CreatedAt).Skip((pagina - 1) * TamanhoPagina).Take(TamanhoPagina).ToListAsync(ct);
        return new Pagina<EventoLinha>(itens.Select(e => new EventoLinha(e.CreatedAt, e.Kind, AdminEventKinds.Label(e.Kind), e.Actor, e.Target, e.Detail)).ToList(),
            total, pagina);
    }

    // ===================== Ações (reversíveis) =====================

    private async Task<User> ContaAsync(Guid id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new AdminException("Conta não encontrada.");

    private async Task<Form> PesquisaAsync(Guid id, CancellationToken ct) =>
        await db.Forms.IgnoreQueryFilters().FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw new AdminException("Pesquisa não encontrada.");

    /// <summary>Encerra as sessões: cookies do site emitidos antes de agora deixam de valer e os tokens do app são revogados.</summary>
    private async Task RevogarSessoesAsync(User u, DateTime agora, CancellationToken ct)
    {
        u.SessionsRevokedAt = agora;
        var tokens = await db.RefreshTokens.Where(t => t.UserId == u.Id && t.RevokedAt == null).ToListAsync(ct);
        foreach (var t in tokens) t.RevokedAt = agora;
    }

    public async Task<string> BloquearAsync(User admin, Guid userId, CancellationToken ct)
    {
        if (userId == admin.Id) throw new AdminException("Você não pode bloquear a sua própria conta.");
        var u = await ContaAsync(userId, ct);
        if (u.BlockedAt is not null) return $"A conta de {u.Name} já estava bloqueada.";
        var agora = DateTime.UtcNow;
        u.BlockedAt = agora;
        await RevogarSessoesAsync(u, agora, ct);
        await db.SaveChangesAsync(ct);
        status.Invalidate(u.Id);
        await events.AddAsync(AdminEventKinds.ContaBloqueada, admin, targetUser: u, ct: ct);
        return $"Conta de {u.Name} bloqueada. As sessões no site e no app foram encerradas.";
    }

    public async Task<string> DesbloquearAsync(User admin, Guid userId, CancellationToken ct)
    {
        var u = await ContaAsync(userId, ct);
        if (u.BlockedAt is null) return $"A conta de {u.Name} não estava bloqueada.";
        u.BlockedAt = null;
        await db.SaveChangesAsync(ct);
        status.Invalidate(u.Id);
        await events.AddAsync(AdminEventKinds.ContaDesbloqueada, admin, targetUser: u, ct: ct);
        return $"Conta de {u.Name} desbloqueada. A pessoa precisa entrar de novo.";
    }

    public async Task<string> EncerrarSessoesAsync(User admin, Guid userId, CancellationToken ct)
    {
        if (userId == admin.Id) throw new AdminException("Para encerrar a sua própria sessão, use \"Sair\".");
        var u = await ContaAsync(userId, ct);
        await RevogarSessoesAsync(u, DateTime.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        status.Invalidate(u.Id);
        await events.AddAsync(AdminEventKinds.SessoesEncerradas, admin, targetUser: u, ct: ct);
        return $"Sessões de {u.Name} encerradas no site e no app. A conta continua ativa: basta entrar de novo.";
    }

    public async Task<string> AlterarLinkAsync(User admin, Guid formId, bool ativo, CancellationToken ct)
    {
        var form = await PesquisaAsync(formId, ct);
        var link = await db.PublicLinks.FirstOrDefaultAsync(l => l.FormId == formId, ct)
            ?? throw new AdminException("Esta pesquisa não tem link público.");
        if (link.IsOpen == ativo) return ativo ? "O link já estava ativo." : "O link já estava desativado.";
        link.IsOpen = ativo;
        await db.SaveChangesAsync(ct);
        await events.AddAsync(ativo ? AdminEventKinds.LinkReativado : AdminEventKinds.LinkDesativado, admin, targetForm: form,
            detail: "/r/" + link.Slug, ct: ct);
        return ativo
            ? $"Link /r/{link.Slug} reativado."
            : $"Link /r/{link.Slug} desativado: quem abrir vê que a pesquisa não está recebendo respostas. O dono pode reativar no painel.";
    }

    public async Task<string> RestaurarAsync(User admin, Guid formId, CancellationToken ct)
    {
        var form = await PesquisaAsync(formId, ct);
        if (form.DeletedAt is null) return "A pesquisa não está na lixeira.";
        form.DeletedAt = null;
        form.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await events.AddAsync(AdminEventKinds.PesquisaRestaurada, admin, targetForm: form, ct: ct);
        return $"Pesquisa “{form.Title}” restaurada. Ela volta para o dono e a equipe como estava.";
    }
}
