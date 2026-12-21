using MilaCollect.Shared;

namespace MilaCollect.Api.Data;

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>"sub" do Google (estável, mesmo se o e-mail mudar).</summary>
    public string GoogleSubject { get; set; } = "";
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string? PictureUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastLoginAt { get; set; } = DateTime.UtcNow;
    /// <summary>Conta bloqueada pela administração: não entra no site nem no app e não sincroniza.</summary>
    public DateTime? BlockedAt { get; set; }
    /// <summary>Sessões (cookie do site e tokens do app) emitidas antes desta data não valem mais.</summary>
    public DateTime? SessionsRevokedAt { get; set; }
    /// <summary>Versão do app usada por último ("1.5.5"; "1.1–1.2" = login antigo; ver AppVersions).</summary>
    public string? AppVersion { get; set; }
    public DateTime? AppSeenAt { get; set; }
}

/// <summary>Registro de eventos da administração: logins, bloqueios, links desativados, restaurações.</summary>
public class AdminEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Tipo (ver AdminEventKinds).</summary>
    public string Kind { get; set; } = "";
    public Guid? ActorId { get; set; }
    /// <summary>Quem fez (nome e e-mail no momento do evento).</summary>
    public string? Actor { get; set; }
    public Guid? TargetUserId { get; set; }
    public Guid? TargetFormId { get; set; }
    /// <summary>Alvo (conta ou pesquisa) como texto, para continuar legível se o alvo for apagado.</summary>
    public string? Target { get; set; }
    public string? Detail { get; set; }
}

/// <summary>Refresh token: só o hash SHA-256 é guardado. Rotativo: cada uso gera outro e revoga o anterior.</summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public string TokenHash { get; set; } = "";
    /// <summary>Todos os tokens de uma mesma sessão (login). Reuso de token revogado revoga a família inteira.</summary>
    public Guid FamilyId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? ReplacedById { get; set; }
    public string? Client { get; set; }
}

/// <summary>Pesquisa no servidor. Cada envio do questionário vira uma FormVersion.</summary>
public class Form
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Id do .milacollect (o mesmo do app), para o app reconhecer a pesquisa.</summary>
    public string ClientFormId { get; set; } = "";
    public Guid OwnerId { get; set; }
    public User? Owner { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public FormVisibility Visibility { get; set; } = FormVisibility.Private;
    /// <summary>Código curto para baixar no app (ex.: K7Q2-MX).</summary>
    public string Code { get; set; } = "";
    public int CurrentVersion { get; set; } = 1;
    /// <summary>Rascunho do editor do site (o .milacollect inteiro), ainda não publicado. null = sem rascunho.</summary>
    public string? DraftJson { get; set; }
    public DateTime? DraftUpdatedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Na lixeira desde (null = ativa). Some de tudo (filtro global); apagada de vez após 30 dias (FormTrash).</summary>
    public DateTime? DeletedAt { get; set; }

    public List<FormVersion> Versions { get; set; } = new();
    public List<FormMember> Members { get; set; } = new();
}

public class FormVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FormId { get; set; }
    public Form? Form { get; set; }
    public int Version { get; set; }
    public int SchemaVersion { get; set; }
    /// <summary>O .milacollect completo (jsonb).</summary>
    public string DefinitionJson { get; set; } = "{}";
    public Guid? CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class FormMember
{
    public Guid FormId { get; set; }
    public Form? Form { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public FormRole Role { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
}

public class Invite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FormId { get; set; }
    public Form? Form { get; set; }
    public string Code { get; set; } = "";
    public string? Email { get; set; }
    public FormRole Role { get; set; } = FormRole.Interviewer;
    public Guid CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public Guid? AcceptedById { get; set; }
    public DateTime? AcceptedAt { get; set; }
}

/// <summary>Resposta. ResponseUid (o mesmo do app) é único: reenviar não duplica (sincronização idempotente).</summary>
public class Response
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ResponseUid { get; set; }
    public Guid FormId { get; set; }
    public Form? Form { get; set; }
    public int FormVersion { get; set; }
    public Guid? SubmittedById { get; set; }
    public string RespondentName { get; set; } = "";
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public ResponseSource Source { get; set; } = ResponseSource.App;
    /// <summary>Versão do app que enviou (a partir da 1.5.5; antes, nula).</summary>
    public string? AppVersion { get; set; }
    public bool Refused { get; set; }
    /// <summary>Respostas no mesmo formato do app (jsonb).</summary>
    public string AnswersJson { get; set; } = "{}";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;

    public List<MediaFile> Media { get; set; } = new();
}

/// <summary>Foto ou áudio de uma resposta, guardado no Backblaze B2.</summary>
public class MediaFile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ResponseId { get; set; }
    public Response? Response { get; set; }
    public string FileName { get; set; } = "";
    /// <summary>Chave no bucket: forms/{formId}/responses/{responseUid}/{arquivo}.</summary>
    public string ObjectKey { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UploadedAt { get; set; }
}

/// <summary>Link público para responder pelo navegador (/r/{slug}).</summary>
public class PublicLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FormId { get; set; }
    public Form? Form { get; set; }
    public string Slug { get; set; } = "";
    public bool IsOpen { get; set; } = true;
    public DateTime? ClosesAt { get; set; }
    public int? MaxResponses { get; set; }
    public bool RequireLogin { get; set; }
    public string? FinalMessage { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
