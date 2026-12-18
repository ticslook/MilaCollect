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
