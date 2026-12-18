namespace MilaCollect.Shared;

/// <summary>Contratos JSON da API (camelCase). O app MAUI vai usar estes mesmos tipos nas próximas fases.</summary>
public sealed record HealthResponse(string Status, string Servico, string Versao, DateTime HoraUtc);

/// <summary>Par de tokens: access token (JWT curto) e refresh token (opaco, 60 dias, rotativo).</summary>
public sealed record TokenResponse(string AccessToken, int ExpiresIn, string RefreshToken, int RefreshExpiresIn);

public sealed record RefreshRequest(string RefreshToken);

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
/// Lote de respostas de UMA pesquisa. Definition = o .milacollect completo (obrigatório na primeira vez em que a
/// pesquisa chega à conta; depois pode ir vazio). Reenviar o mesmo lote não duplica nada (ResponseUid).
/// </summary>
public sealed record SyncRequest(
    string FormId,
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
