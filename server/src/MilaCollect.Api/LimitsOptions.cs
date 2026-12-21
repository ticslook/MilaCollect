namespace MilaCollect.Api;

/// <summary>
/// Limites contra abuso (seção "Limites" da configuração; ex.: variável de ambiente Limites__FormsPerAccount).
/// Os padrões cabem com folga no uso normal de uma equipe de pesquisa.
/// </summary>
public sealed class LimitsOptions
{
    public const string Section = "Limites";

    /// <summary>Envios por minuto de cada conta nas rotas que gravam (sincronizar lotes, publicar, convidar).
    /// Cada lote de sincronização leva até 50 respostas, então 60/min dá folga de sobra.</summary>
    public int RequestsPerMinute { get; set; } = 60;

    /// <summary>Pesquisas que uma conta pode ter como dona.</summary>
    public int FormsPerAccount { get; set; } = 100;

    /// <summary>Fotos e áudios (MB) somados nas pesquisas de que a conta é dona.</summary>
    public int MediaMegabytesPerAccount { get; set; } = 5000;

    /// <summary>Tamanho máximo das respostas de uma entrevista vindas do app (caracteres do JSON).</summary>
    public int MaxAnswersJsonChars { get; set; } = 512 * 1024;

    /// <summary>Envios pelo link público a cada 10 minutos, por endereço de internet e por pesquisa
    /// (Limites__LinkPublicoPorIp). Num evento, a plateia inteira sai pelo mesmo IP do Wi-Fi: 600 cobre um auditório.
    /// As outras proteções continuam: campo invisível, tempo mínimo de 3 s, tamanho máximo, limite e prazo do link.</summary>
    public int LinkPublicoPorIp { get; set; } = 600;

    public long MediaBytesPerAccount => Math.Max(1, MediaMegabytesPerAccount) * 1024L * 1024L;
}
