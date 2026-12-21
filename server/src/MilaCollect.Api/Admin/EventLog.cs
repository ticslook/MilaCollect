using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;

namespace MilaCollect.Api.Admin;

/// <summary>Tipos do registro de eventos (texto curto no banco) e o rótulo mostrado na administração.</summary>
public static class AdminEventKinds
{
    public const string LoginSite = "login_site";
    public const string LoginApp = "login_app";
    public const string LoginRecusado = "login_recusado";
    public const string ContaBloqueada = "conta_bloqueada";
    public const string ContaDesbloqueada = "conta_desbloqueada";
    public const string SessoesEncerradas = "sessoes_encerradas";
    public const string LinkDesativado = "link_desativado";
    public const string LinkReativado = "link_reativado";
    public const string PesquisaRestaurada = "pesquisa_restaurada";

    public static readonly string[] Logins = [LoginSite, LoginApp, LoginRecusado];

    public static string Label(string kind) => kind switch
    {
        LoginSite => "Entrou no site",
        LoginApp => "Entrou no app",
        LoginRecusado => "Login recusado (conta bloqueada)",
        ContaBloqueada => "Conta bloqueada",
        ContaDesbloqueada => "Conta desbloqueada",
        SessoesEncerradas => "Sessões encerradas",
        LinkDesativado => "Link público desativado",
        LinkReativado => "Link público reativado",
        PesquisaRestaurada => "Pesquisa restaurada da lixeira",
        _ => kind
    };
}

/// <summary>Grava eventos no registro. Falha ao gravar nunca derruba o login nem a ação.</summary>
public sealed class EventLog(AppDbContext db, ILogger<EventLog> log)
{
    /// <summary>Eventos mais velhos que isso são apagados pela limpeza diária.</summary>
    public static readonly TimeSpan Retencao = TimeSpan.FromDays(365);

    public static string Pessoa(User u) => $"{u.Name} <{u.Email}>";

    public async Task AddAsync(string kind, User? actor, User? targetUser = null, Form? targetForm = null,
        string? detail = null, CancellationToken ct = default)
    {
        try
        {
            db.AdminEvents.Add(new AdminEvent
            {
                Kind = kind,
                ActorId = actor?.Id,
                Actor = actor is null ? null : Cut(Pessoa(actor), 400),
                TargetUserId = targetUser?.Id,
                TargetFormId = targetForm?.Id,
                Target = Cut(targetUser is not null ? Pessoa(targetUser) : targetForm is not null ? $"{targetForm.Title} ({targetForm.Code})" : null, 400),
                Detail = Cut(detail, 1000)
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Não foi possível gravar o evento {Kind} no registro.", kind);
        }
    }

    /// <summary>Apaga eventos com mais de um ano (limpeza diária).</summary>
    public async Task<int> PurgeOldAsync(DateTime now, CancellationToken ct = default) =>
        await db.AdminEvents.Where(e => e.CreatedAt < now - Retencao).ExecuteDeleteAsync(ct);

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
