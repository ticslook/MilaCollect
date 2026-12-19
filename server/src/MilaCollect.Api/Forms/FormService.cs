using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Data;
using MilaCollect.Models;
using MilaCollect.Shared;

namespace MilaCollect.Api.Forms;

/// <summary>Erro de regra de negócio, com mensagem em português para quem usa (vira ApiError na API).</summary>
public sealed class FormException(string code, string message, int status = StatusCodes.Status400BadRequest) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;

    public static FormException NotFound(string what = "Pesquisa não encontrada.") => new("nao_encontrada", what, StatusCodes.Status404NotFound);
    public static FormException Forbidden(string message) => new("sem_permissao", message, StatusCodes.Status403Forbidden);
}

/// <summary>
/// Regras das pesquisas no servidor: papéis, publicação de versões, equipe e convites. Usado pela API (app) e
/// pelas páginas do site, para as duas aplicarem exatamente as mesmas permissões.
/// </summary>
public sealed class FormService(AppDbContext db, Microsoft.Extensions.Options.IOptions<LimitsOptions>? limits = null)
{
    private int MaxFormsPerAccount => Math.Max(1, limits?.Value.FormsPerAccount ?? new LimitsOptions().FormsPerAccount);

    public const int InviteDays = 7;
    public const int MaxDefinitionChars = 8 * 1024 * 1024;
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // sem 0/O, 1/I

    public AppDbContext Db => db;

    // ===================== Papéis =====================

    public Task<FormRole?> RoleAsync(Guid formId, Guid userId, CancellationToken ct = default) =>
        db.FormMembers.Where(m => m.FormId == formId && m.UserId == userId)
            .Select(m => (FormRole?)m.Role).FirstOrDefaultAsync(ct);

    public static bool CanEdit(FormRole? role) => role is FormRole.Owner or FormRole.Editor;
    public static bool CanSeeAll(FormRole? role) => role is FormRole.Owner or FormRole.Editor;

    public static string RoleLabel(FormRole? role) => role switch
    {
        FormRole.Owner => "Dono",
        FormRole.Editor => "Editor",
        FormRole.Interviewer => "Entrevistador",
        _ => "Visitante"
    };

    /// <summary>Pesquisa + papel; lança 404 se não existe e 403 se a pessoa não participa (nem é pública, quando permitido).</summary>
    public async Task<(Form Form, FormRole? Role)> AccessAsync(Guid formId, Guid userId, bool allowPublic = false, CancellationToken ct = default)
    {
        var form = await db.Forms.Include(f => f.Owner).FirstOrDefaultAsync(f => f.Id == formId, ct) ?? throw FormException.NotFound();
        var role = await RoleAsync(formId, userId, ct);
        if (role is null && !(allowPublic && form.Visibility == FormVisibility.Public))
            throw FormException.Forbidden("Você não participa desta pesquisa.");
        return (form, role);
    }

    // ===================== Listas =====================

    /// <param name="publishedOnly">Só as que já têm versão (o app não baixa rascunho do editor do site).</param>
    public async Task<List<FormSummary>> ListForUserAsync(Guid userId, CancellationToken ct = default, bool publishedOnly = false)
    {
        var rows = await db.FormMembers.Where(m => m.UserId == userId && (!publishedOnly || db.FormVersions.Any(v => v.FormId == m.FormId)))
            .Select(m => new
            {
                m.Form!.Id, m.Form.ClientFormId, m.Form.Title, m.Form.Description, m.Role, m.Form.CurrentVersion, m.Form.Code,
                m.Form.Visibility, OwnerName = m.Form.Owner!.Name, m.Form.UpdatedAt,
                // Entrevistador conta só as próprias respostas.
                Count = m.Role == FormRole.Interviewer
                    ? db.Responses.Count(r => r.FormId == m.FormId && r.SubmittedById == userId)
                    : db.Responses.Count(r => r.FormId == m.FormId)
            })
            .ToListAsync(ct);
        return rows.OrderByDescending(r => r.UpdatedAt)
            .Select(r => new FormSummary(r.Id, r.ClientFormId, r.Title, r.Description, r.Role, r.CurrentVersion, r.Code, r.Visibility,
                r.OwnerName, r.Count, r.UpdatedAt)).ToList();
    }

    public async Task<List<FormSummary>> ListPublicAsync(string? search, CancellationToken ct = default)
    {
        var q = db.Forms.Where(f => f.Visibility == FormVisibility.Public);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            q = q.Where(f => f.Title.ToLower().Contains(term) || (f.Description != null && f.Description.ToLower().Contains(term)));
        }
        return await q.OrderByDescending(f => f.UpdatedAt).Take(100)
            .Select(f => new FormSummary(f.Id, f.ClientFormId, f.Title, f.Description, null, f.CurrentVersion, f.Code, f.Visibility,
                f.Owner!.Name, 0, f.UpdatedAt))
            .ToListAsync(ct);
    }

    /// <summary>Por código (ex.: K7Q2-MXR4): pesquisa pública ou da qual a pessoa participa.</summary>
    public async Task<FormSummary> FindByCodeAsync(string code, Guid? userId, CancellationToken ct = default)
    {
        var normalized = NormalizeCode(code);
        var form = await db.Forms.Include(f => f.Owner).FirstOrDefaultAsync(f => f.Code == normalized, ct);
        FormRole? role = form is not null && userId is Guid uid ? await RoleAsync(form.Id, uid, ct) : null;
        if (form is null || (role is null && form.Visibility != FormVisibility.Public))
            throw FormException.NotFound("Código não encontrado. Confira o código ou peça um convite a quem criou a pesquisa.");
        return new FormSummary(form.Id, form.ClientFormId, form.Title, form.Description, role, form.CurrentVersion, form.Code,
            form.Visibility, form.Owner?.Name ?? "", 0, form.UpdatedAt);
    }

    public static string NormalizeCode(string code)
    {
        var clean = new string((code ?? "").ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        return clean.Length == 8 ? $"{clean[..4]}-{clean[4..]}" : clean;
    }

    // ===================== Questionário =====================

    public async Task<FormDownload> DownloadAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (form, role) = await AccessAsync(formId, userId, allowPublic: true, ct);
        var version = await CurrentVersionAsync(form.Id, ct) ?? throw FormException.NotFound("Esta pesquisa ainda não tem questionário.");
        return new FormDownload(form.Id, form.ClientFormId, form.Title, version.Version, role, form.Code, version.DefinitionJson);
    }

    public const int MaxVersionChecks = 200;

    /// <summary>
    /// Versão publicada mais recente de cada pesquisa pedida, para o app avisar "nova versão". Leve: só ids e números.
    /// Fica de fora o que a pessoa não pode mais baixar (privada sem ser da equipe), o que não existe e o que não tem versão.
    /// </summary>
    public async Task<List<FormVersionInfo>> VersionsAsync(Guid userId, IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var list = ids.Where(i => i != Guid.Empty).Distinct().Take(MaxVersionChecks).ToList();
        if (list.Count == 0) return new();
        var rows = await db.Forms
            .Where(f => list.Contains(f.Id)
                        && (f.Visibility == FormVisibility.Public || db.FormMembers.Any(m => m.FormId == f.Id && m.UserId == userId)))
            .Select(f => new { f.Id, Version = db.FormVersions.Where(v => v.FormId == f.Id).Max(v => (int?)v.Version) })
            .ToListAsync(ct);
        return rows.Where(r => r.Version is not null).Select(r => new FormVersionInfo(r.Id, r.Version!.Value)).ToList();
    }

    public Task<FormVersion?> CurrentVersionAsync(Guid formId, CancellationToken ct = default) =>
        db.FormVersions.Where(v => v.FormId == formId).OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);

    /// <summary>Questionário da versão atual já convertido (null se não há versão ou o JSON é inválido).</summary>
    public async Task<FormDefinition?> DefinitionAsync(Guid formId, CancellationToken ct = default)
    {
        var v = await CurrentVersionAsync(formId, ct);
        return v is null ? null : ParseDefinition(v.DefinitionJson);
    }

    /// <summary>Lê o .milacollect (cabeçalho + "formulario") ou um FormDefinition puro.</summary>
    public static FormDefinition? ParseDefinition(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var element = root.TryGetProperty("formulario", out var f) && f.ValueKind == JsonValueKind.Object ? f : root;
            var def = element.Deserialize<FormDefinition>(FormJson.Options);
            if (def is null) return null;
            if (root.TryGetProperty("versao", out var v) && v.TryGetInt32(out var version) && version > def.Version) def.Version = version;
            return def;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Publica o questionário (app ou site). Com ServerFormId: precisa ser dono ou editor dela. Sem: a pesquisa da conta
    /// com o mesmo id do app, ou uma nova. Mesma versão = atualiza o texto; versão maior = nova versão.
    /// </summary>
    public async Task<PublishResult> PublishAsync(User me, PublishRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Definition) || req.Definition.Length > MaxDefinitionChars)
            throw new FormException("questionario_invalido", "Questionário vazio ou grande demais.");
        var def = ParseDefinition(req.Definition)
                  ?? throw new FormException("questionario_invalido", "O questionário enviado não é válido.");
        if (def.SchemaVersion > FormDefinition.CurrentSchemaVersion && req.SchemaVersion > FormDefinition.CurrentSchemaVersion)
            throw new FormException("versao_esquema", "Este questionário foi feito numa versão mais nova do MilaCollect.");

        var (form, role, created) = await ResolveAsync(me, req.FormId, req.ServerFormId, req.Title ?? def.Title, req.Version, ct);
        if (!CanEdit(role))
            throw FormException.Forbidden("Só o dono e os editores podem publicar versões desta pesquisa.");

        var version = Math.Max(1, req.Version);
        if (version < form.CurrentVersion)
            throw new FormException("versao_antiga",
                $"O servidor já tem a versão {form.CurrentVersion} desta pesquisa. Baixe a versão nova antes de publicar.", StatusCodes.Status409Conflict);

        await SaveVersionAsync(form, me.Id, version, Math.Max(req.SchemaVersion, def.SchemaVersion), req.Definition, def, ct);
        await db.SaveChangesAsync(ct);
        return new PublishResult(form.Id, form.Code, form.CurrentVersion, created, role!.Value);
    }

    /// <summary>Grava (ou atualiza) a versão e os dados da pesquisa. Não chama SaveChanges.</summary>
    public async Task SaveVersionAsync(Form form, Guid userId, int version, int schemaVersion, string definition, FormDefinition? def,
        CancellationToken ct, string? fallbackTitle = null)
    {
        var existing = db.Entry(form).State == EntityState.Added
            ? null
            : await db.FormVersions.FirstOrDefaultAsync(v => v.FormId == form.Id && v.Version == version, ct);
        if (existing is null)
            db.FormVersions.Add(new FormVersion
            {
                FormId = form.Id, Version = version, SchemaVersion = schemaVersion, DefinitionJson = definition, CreatedById = userId
            });
        else
        {
            existing.DefinitionJson = definition;
            existing.SchemaVersion = schemaVersion;
        }
        if (version >= form.CurrentVersion)
        {
            form.CurrentVersion = version;
            if (def is not null)
            {
                if (!string.IsNullOrWhiteSpace(def.Title)) form.Title = Trim(def.Title, 300)!;
                form.Description = Trim(def.Description, 2000);
            }
            if ((def is null || string.IsNullOrWhiteSpace(def.Title)) && Trim(fallbackTitle, 300) is { } title) form.Title = title;
        }
        form.UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// A pesquisa em que a pessoa trabalha. Com <paramref name="serverFormId"/> (pesquisa baixada do servidor ou publicada
    /// dele): sempre a original, se a pessoa é da equipe ou a pesquisa é pública (aí sem papel: só envia respostas);
    /// privada sem acesso = recusa, nunca uma cópia silenciosa. Sem: a da conta com o mesmo id do app, a de uma equipe
    /// com o mesmo id ou uma nova na conta dela. "Duplicar" no app gera outro id e não leva o id do servidor.
    /// </summary>
    public const string PrivateNoAccessMessage =
        "Esta pesquisa é privada e esta conta não faz parte da equipe dela. Peça um convite a quem criou a pesquisa; " +
        "as respostas ficam guardadas no aparelho até lá.";

    public async Task<(Form Form, FormRole? Role, bool Created)> ResolveAsync(User me, string clientFormId, Guid? serverFormId,
        string? title, int version, CancellationToken ct)
    {
        clientFormId = (clientFormId ?? "").Trim();
        if (clientFormId.Length is 0 or > 100) throw new FormException("pesquisa_invalida", "Identificador da pesquisa inválido.");

        if (serverFormId is Guid sid)
        {
            if (await db.Forms.IgnoreQueryFilters().AnyAsync(f => f.Id == sid && f.DeletedAt != null, ct))
                throw FormTrash.DeletedError();
            var member = await db.FormMembers.Include(m => m.Form)
                .FirstOrDefaultAsync(m => m.FormId == sid && m.UserId == me.Id, ct);
            if (member?.Form is not null) return (member.Form, member.Role, false);

            var target = await db.Forms.FirstOrDefaultAsync(f => f.Id == sid, ct);
            if (target is not null)
            {
                if (target.Visibility == FormVisibility.Public) return (target, null, false);
                throw new FormException("pesquisa_privada", PrivateNoAccessMessage, StatusCodes.Status403Forbidden);
            }
            // Pesquisa apagada no servidor: segue como antes (a da conta ou uma nova), para as respostas não se perderem.
        }

        var own = await db.Forms.IgnoreQueryFilters().FirstOrDefaultAsync(f => f.OwnerId == me.Id && f.ClientFormId == clientFormId, ct);
        if (own?.DeletedAt is not null) throw FormTrash.DeletedError();
        if (own is not null) return (own, await RoleAsync(own.Id, me.Id, ct) ?? FormRole.Owner, false);

        var team = await db.FormMembers.Include(m => m.Form)
            .Where(m => m.UserId == me.Id && m.Form!.ClientFormId == clientFormId)
            .OrderBy(m => m.Role).FirstOrDefaultAsync(ct);
        if (team?.Form is not null) return (team.Form, team.Role, false);

        await EnsureFormQuotaAsync(me.Id, ct);

        var form = new Form
        {
            ClientFormId = clientFormId,
            OwnerId = me.Id,
            Title = Trim(title, 300) ?? "Pesquisa sem título",
            CurrentVersion = Math.Max(1, version),
            Code = await NewCodeAsync(ct)
        };
        form.Members.Add(new FormMember { UserId = me.Id, Role = FormRole.Owner });
        db.Forms.Add(form);
        return (form, FormRole.Owner, true);
    }

    /// <summary>Limite de pesquisas por conta (Limites__FormsPerAccount; ver LimitsOptions).</summary>
    public async Task EnsureFormQuotaAsync(Guid ownerId, CancellationToken ct = default)
    {
        if (await db.Forms.CountAsync(f => f.OwnerId == ownerId, ct) >= MaxFormsPerAccount)
            throw new FormException("limite_pesquisas",
                $"Esta conta já tem {MaxFormsPerAccount} pesquisas no servidor, o máximo permitido.",
                StatusCodes.Status409Conflict);
    }

    public async Task SetVisibilityAsync(Guid formId, Guid userId, FormVisibility visibility, CancellationToken ct = default)
    {
        var (form, role) = await AccessAsync(formId, userId, ct: ct);
        if (role != FormRole.Owner) throw FormException.Forbidden("Só o dono muda a visibilidade da pesquisa.");
        form.Visibility = visibility;
        form.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    // ===================== Equipe =====================

    public async Task<List<MemberInfo>> MembersAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (_, role) = await AccessAsync(formId, userId, ct: ct);
        if (!CanSeeAll(role)) throw FormException.Forbidden("Só o dono e os editores veem a equipe.");
        return await db.FormMembers.Where(m => m.FormId == formId)
            .OrderBy(m => m.Role).ThenBy(m => m.User!.Name)
            .Select(m => new MemberInfo(m.UserId, m.User!.Name, m.User.Email, m.User.PictureUrl, m.Role, m.JoinedAt))
            .ToListAsync(ct);
    }

    public async Task<Invite> CreateInviteAsync(Guid formId, Guid userId, string? email, FormRole role, CancellationToken ct = default)
    {
        var (_, myRole) = await AccessAsync(formId, userId, ct: ct);
        if (myRole != FormRole.Owner) throw FormException.Forbidden("Só o dono convida pessoas para a equipe.");
        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
        if (email is not null && (email.Length > 320 || !email.Contains('@') || email.Contains(' ')))
            throw new FormException("email_invalido", "Digite um e-mail válido.");
        if (!Enum.IsDefined(role)) throw new FormException("papel_invalido", "Papel inválido.");
        // Link aberto ("qualquer pessoa com o link") só para entrevistador: dono e editor veem todas as respostas,
        // e um link encaminhado sem querer daria isso a qualquer um.
        if (email is null && !OpenInviteAllowed(role))
            throw new FormException("convite_precisa_email", "Para convidar como Dono ou Editor, digite o e-mail da pessoa.");

        var invite = new Invite
        {
            FormId = formId,
            Code = await NewInviteCodeAsync(ct),
            Email = email,
            Role = role,
            CreatedById = userId,
            ExpiresAt = DateTime.UtcNow.AddDays(InviteDays)
        };
        db.Invites.Add(invite);
        await db.SaveChangesAsync(ct);
        return invite;
    }

    public async Task<List<Invite>> PendingInvitesAsync(Guid formId, Guid userId, CancellationToken ct = default)
    {
        var (_, role) = await AccessAsync(formId, userId, ct: ct);
        if (role != FormRole.Owner) return new();
        var now = DateTime.UtcNow;
        return await db.Invites.Where(i => i.FormId == formId && i.ExpiresAt > now && (i.Email == null || i.AcceptedAt == null))
            .OrderByDescending(i => i.CreatedAt).ToListAsync(ct);
    }

    public async Task RevokeInviteAsync(Guid formId, Guid inviteId, Guid userId, CancellationToken ct = default)
    {
        var (_, role) = await AccessAsync(formId, userId, ct: ct);
        if (role != FormRole.Owner) throw FormException.Forbidden("Só o dono cancela convites.");
        await db.Invites.Where(i => i.Id == inviteId && i.FormId == formId).ExecuteDeleteAsync(ct);
    }

    /// <summary>Convite: válido se não venceu; o de e-mail vale uma vez e só para aquele e-mail.</summary>
    public async Task<InviteInfo> InviteInfoAsync(string code, string baseUrl, string? userEmail, CancellationToken ct = default)
    {
        var invite = await db.Invites.Include(i => i.Form)
            .FirstOrDefaultAsync(i => i.Code == NormalizeInviteCode(code), ct) ?? throw FormException.NotFound("Convite não encontrado.");
        var inviter = await db.Users.Where(u => u.Id == invite.CreatedById).Select(u => u.Name).FirstOrDefaultAsync(ct) ?? "";
        string? problem = null;
        if (invite.ExpiresAt <= DateTime.UtcNow) problem = "Este convite venceu. Peça outro a quem convidou.";
        else if (invite.Email is not null && invite.AcceptedAt is not null) problem = "Este convite já foi usado.";
        else if (invite.Email is null && !OpenInviteAllowed(invite.Role))
            problem = "Este convite não vale mais. Peça um convite novo, com o seu e-mail, a quem convidou.";
        else if (invite.Email is not null && userEmail is not null && !string.Equals(invite.Email, userEmail, StringComparison.OrdinalIgnoreCase))
            problem = $"Este convite é para {MaskEmail(invite.Email)}. Entre com essa conta Google.";
        return new InviteInfo(invite.Code, InviteUrl(baseUrl, invite.Code), invite.FormId, invite.Form!.Title, invite.Role, invite.Email,
            inviter, invite.ExpiresAt, problem is null, problem);
    }

    public async Task<AcceptInviteResult> AcceptInviteAsync(string code, User me, CancellationToken ct = default)
    {
        var info = await InviteInfoAsync(code, "", me.Email, ct);
        if (!info.Valid) throw new FormException("convite_invalido", info.Problem!, StatusCodes.Status409Conflict);
        var invite = await db.Invites.Include(i => i.Form).FirstAsync(i => i.Code == info.Code, ct);

        var member = await db.FormMembers.FirstOrDefaultAsync(m => m.FormId == invite.FormId && m.UserId == me.Id, ct);
        if (member is null)
            db.FormMembers.Add(member = new FormMember { FormId = invite.FormId, UserId = me.Id, Role = invite.Role });
        else if (invite.Role < member.Role)
            member.Role = invite.Role; // fica com o papel de mais permissão
        if (invite.Email is not null)
        {
            invite.AcceptedById = me.Id;
            invite.AcceptedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        return new AcceptInviteResult(invite.FormId, invite.Form!.ClientFormId, invite.Form.Title, member.Role);
    }

    public async Task ChangeRoleAsync(Guid formId, Guid memberId, FormRole role, Guid userId, CancellationToken ct = default)
    {
        var (_, myRole) = await AccessAsync(formId, userId, ct: ct);
        if (myRole != FormRole.Owner) throw FormException.Forbidden("Só o dono muda os papéis da equipe.");
        var member = await db.FormMembers.FirstOrDefaultAsync(m => m.FormId == formId && m.UserId == memberId, ct)
                     ?? throw FormException.NotFound("Pessoa não encontrada na equipe.");
        if (member.Role == FormRole.Owner && role != FormRole.Owner && await OwnersAsync(formId, ct) <= 1)
            throw new FormException("ultimo_dono", "A pesquisa precisa de pelo menos um dono.");
        member.Role = role;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>O dono remove alguém; qualquer pessoa pode sair (menos o último dono). As respostas enviadas ficam.</summary>
    public async Task RemoveMemberAsync(Guid formId, Guid memberId, Guid userId, CancellationToken ct = default)
    {
        var (_, myRole) = await AccessAsync(formId, userId, ct: ct);
        if (memberId != userId && myRole != FormRole.Owner) throw FormException.Forbidden("Só o dono remove pessoas da equipe.");
        var member = await db.FormMembers.FirstOrDefaultAsync(m => m.FormId == formId && m.UserId == memberId, ct)
                     ?? throw FormException.NotFound("Pessoa não encontrada na equipe.");
        if (member.Role == FormRole.Owner && await OwnersAsync(formId, ct) <= 1)
            throw new FormException("ultimo_dono", "A pesquisa precisa de pelo menos um dono.");
        db.FormMembers.Remove(member);
        await db.SaveChangesAsync(ct);
    }

    private Task<int> OwnersAsync(Guid formId, CancellationToken ct) =>
        db.FormMembers.CountAsync(m => m.FormId == formId && m.Role == FormRole.Owner, ct);

    /// <summary>Convite sem e-mail (qualquer pessoa com o link) só pode ser de entrevistador.</summary>
    public static bool OpenInviteAllowed(FormRole role) => role == FormRole.Interviewer;

    public static string InviteUrl(string baseUrl, string code) => $"{baseUrl.TrimEnd('/')}/convite/{code}";

    public static string NormalizeInviteCode(string code) => NormalizeCode(code);

    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        return at <= 1 ? email : $"{email[0]}***{email[(at - 1)..]}";
    }

    // ===================== Códigos =====================

    public async Task<string> NewCodeAsync(CancellationToken ct = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            var code = RandomCode();
            if (attempt >= 5 || !await db.Forms.IgnoreQueryFilters().AnyAsync(f => f.Code == code, ct)) return code;
        }
    }

    private async Task<string> NewInviteCodeAsync(CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var code = RandomCode();
            if (attempt >= 5 || !await db.Invites.AnyAsync(i => i.Code == code, ct)) return code;
        }
    }

    /// <summary>XXXX-XXXX sem letras/números parecidos.</summary>
    public static string RandomCode()
    {
        var chars = RandomNumberGenerator.GetItems<char>(CodeAlphabet, 8);
        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
    }

    internal static string? Trim(string? s, int max)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > max ? s[..max] : s;
    }
}
