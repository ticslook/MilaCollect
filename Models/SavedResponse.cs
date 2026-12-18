using SQLite;

namespace MilaCollect.Models;

public class SavedResponse
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public string FormId { get; set; } = "";
    public string RespondentName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string AnswersJson { get; set; } = "{}";
    public DateTime? SyncedAt { get; set; }

    /// <summary>
    /// true enquanto o questionário está em preenchimento (rascunho salvo automaticamente).
    /// Rascunhos não entram na contagem de coletadas nem na sincronização.
    /// Registros antigos (antes desta coluna existir) ficam com false = finalizados.
    /// </summary>
    public bool IsDraft { get; set; }

    /// <summary>Bloco em que o rascunho parou, para retomar no mesmo ponto.</summary>
    public int DraftBlockIndex { get; set; }

    public DateTime? UpdatedAt { get; set; }

    /// <summary>Versão do questionário usada nesta resposta. 0 = registro antigo (equivale à versão 1).</summary>
    public int FormVersion { get; set; }

    /// <summary>Finalizada porque o(a) participante não concordou com o termo ("Recusou participar").</summary>
    public bool Refused { get; set; }

    /// <summary>Identificador único e permanente (UUID): evita duplicar a resposta ao transferir entre aparelhos.</summary>
    [Indexed]
    public string? ResponseUid { get; set; }

    /// <summary>Aparelho em que a resposta foi coletada (id estável e nome amigável).</summary>
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }

    [Ignore]
    public int EffectiveFormVersion => FormVersion <= 0 ? 1 : FormVersion;
}
