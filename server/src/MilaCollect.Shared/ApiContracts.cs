namespace MilaCollect.Shared;

/// <summary>Contratos JSON da API (camelCase). O app MAUI vai usar estes mesmos tipos nas próximas fases.</summary>
public sealed record HealthResponse(string Status, string Servico, string Versao, DateTime HoraUtc);

/// <summary>Par de tokens: access token (JWT curto) e refresh token (opaco, 60 dias, rotativo).</summary>
public sealed record TokenResponse(string AccessToken, int ExpiresIn, string RefreshToken, int RefreshExpiresIn);

public sealed record RefreshRequest(string RefreshToken);

/// <summary>Troca do código de uso único do login do app (PKCE) pelos tokens.</summary>
public sealed record LoginExchangeRequest(string Code, string CodeVerifier);

/// <summary>Tokens + dados da pessoa (o que antes ia na URL milacollect://).</summary>
public sealed record LoginExchangeResponse(string AccessToken, int ExpiresIn, string RefreshToken, int RefreshExpiresIn,
    string Name, string Email, string? Picture);

public sealed record MeResponse(Guid Id, string Name, string Email, string? Picture, DateTime CreatedAt);

public sealed record ApiError(string Erro, string Mensagem);

/// <summary>Papel de uma pessoa numa pesquisa.</summary>
public enum FormRole
{
    Owner = 0,       // dono: edita, publica, gerencia a equipe e apaga
    Editor = 1,      // edita o questionário e vê as respostas
    Interviewer = 2  // baixa a pesquisa e envia respostas; vê só as próprias
}

public enum FormVisibility
{
    Private = 0,
    Public = 1
}

public enum ResponseSource
{
    App = 0,
    Link = 1
}

// ===================== Sincronização (app → servidor) =====================

/// <summary>
/// Lote de respostas de UMA pesquisa. ServerFormId (pesquisa baixada do servidor) faz as respostas entrarem nela,
/// se a pessoa for da equipe. Definition = o .milacollect completo (obrigatório na primeira vez em que a
/// pesquisa chega à conta; depois pode ir vazio). Reenviar o mesmo lote não duplica nada (ResponseUid).
/// </summary>
public sealed record SyncRequest(
    string FormId,
    Guid? ServerFormId,
    int FormVersion,
    int SchemaVersion,
    string? Title,
    string? Definition,
    List<SyncResponseItem> Responses);

public sealed record SyncResponseItem(
    Guid ResponseUid,
    int FormVersion,
    string? RespondentName,
    string? DeviceId,
    string? DeviceName,
    bool Refused,
    string AnswersJson,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    List<SyncMediaItem>? Media);

public sealed record SyncMediaItem(string FileName, string? ContentType, long SizeBytes);

/// <summary>Uma URL pré-assinada (PUT) para enviar o arquivo direto ao armazenamento, com este Content-Type.</summary>
public sealed record SyncUpload(string FileName, string Url, string ContentType);

/// <summary>
/// Resultado de cada resposta. Status: criada, atualizada, igual, outra_conta (já está no servidor, em outra conta)
/// ou erro (Mensagem diz o motivo). Complete = dados e toda a mídia já estão no servidor.
/// </summary>
public sealed record SyncResponseResult(Guid ResponseUid, string Status, string? Mensagem, bool Complete, List<SyncUpload> Uploads);

public sealed record SyncResult(Guid ServerFormId, string FormCode, List<SyncResponseResult> Responses);

/// <summary>Arquivos que o app terminou de enviar (o servidor confere no armazenamento).</summary>
public sealed record MediaConfirmRequest(Guid ResponseUid, List<string> FileNames);

public sealed record MediaConfirmResult(Guid ResponseUid, bool Complete, List<string> Missing);

/// <summary>Resposta guardada no servidor (conferência no app ou no site).</summary>
public sealed record ServerResponseSummary(
    Guid ResponseUid, string FormId, string FormTitle, int FormVersion, string? DeviceName, bool Refused,
    DateTime CreatedAt, DateTime UpdatedAt, DateTime ReceivedAt, int MediaCount, int MediaUploaded);

// ===================== Pesquisas no servidor =====================

/// <summary>Pesquisa vista por uma pessoa. Role = papel dela (null = pública, sem participar).</summary>
public sealed record FormSummary(
    Guid Id, string ClientFormId, string Title, string? Description, FormRole? Role, int CurrentVersion, string Code,
    FormVisibility Visibility, string OwnerName, int ResponseCount, DateTime UpdatedAt);

/// <summary>Questionário para baixar: Definition = o .milacollect da versão atual.</summary>
/// <summary>POST /api/forms/versions: o app pergunta só a versão publicada das pesquisas baixadas (sem o questionário).</summary>
public sealed record FormVersionsRequest(List<Guid>? Ids);

/// <summary>POST /api/auth/web-session: abrir o painel da pesquisa no app (WebView) já logado.</summary>
public sealed record WebSessionRequest(Guid FormId);
public sealed record WebSessionResponse(string Url);

/// <summary>GET /api/app/latest: versão mais nova do app. VersionCode 0 = nada a oferecer.
/// MinimumVersionCode: abaixo dele, a atualização é obrigatória.</summary>
public sealed record AppLatestResponse(string? VersionName, int VersionCode, string? Url, string? Size,
    string[] Notes, int MinimumVersionCode);
/// <summary>Só volta o que a pessoa ainda pode baixar (da equipe ou pública) e que tem versão publicada.</summary>
public sealed record FormVersionInfo(Guid Id, int Version);

public sealed record FormDownload(Guid Id, string ClientFormId, string Title, int Version, FormRole? Role, string Code, string Definition);

/// <summary>Publicar (ou atualizar) uma pesquisa criada no app. Definition = .milacollect.</summary>
public sealed record PublishRequest(string FormId, Guid? ServerFormId, int Version, int SchemaVersion, string? Title, string Definition);

public sealed record PublishResult(Guid ServerFormId, string Code, int Version, bool Created, FormRole Role);

// ===================== Equipe =====================

public sealed record MemberInfo(Guid UserId, string Name, string Email, string? Picture, FormRole Role, DateTime JoinedAt);

public sealed record CreateInviteRequest(string? Email, FormRole Role);

public sealed record InviteInfo(string Code, string Url, Guid FormId, string FormTitle, FormRole Role, string? Email, string InvitedBy,
    DateTime ExpiresAt, bool Valid, string? Problem);

public sealed record AcceptInviteResult(Guid FormId, string ClientFormId, string Title, FormRole Role);

// ===================== Responder por link =====================

/// <summary>Envio de uma resposta pelo navegador. Website = campo-isca (vazio para pessoas). ElapsedMs = tempo na página.</summary>
public sealed record PublicSubmitRequest(Guid ResponseUid, Dictionary<string, string> Answers, string? Website, long ElapsedMs, bool Refused);

/// <summary>PendingUploads = arquivos (fotos) que o navegador ainda deve enviar.</summary>
public sealed record PublicSubmitResult(Guid ResponseUid, List<string> PendingUploads, string? FinalMessage);
