namespace MilaCollect.Models;

public class ResponseListItem
{
    public int Id { get; set; }
    public string FormId { get; set; } = "";
    public string FormTitle { get; set; } = "";
    public string RespondentName { get; set; } = "";
    public string CreatedAtLabel { get; set; } = "";
    public string StatusLabel { get; set; } = "";
    public Color StatusColor { get; set; } = Colors.Gray;

    // Usados nos cartões de "Continue de onde parou"
    public bool IsDraft { get; set; }
    /// <summary>Finalizada (ou recusa) ainda não enviada ao servidor.</summary>
    public bool CanSync { get; set; }
    public string ProgressLabel { get; set; } = "";
    public double Progress { get; set; }

    /// <summary>Linha de apoio no cartão dentro do grupo da aba Respostas.</summary>
    public string Subtitle => IsDraft ? $"{RespondentName}  ·  {ProgressLabel}" : RespondentName;

    /// <summary>Título curto do cartão dentro do grupo: data da coleta (rascunho: da última alteração).</summary>
    public string RowTitle { get; set; } = "";

    /// <summary>Data para ordenar (mais recente primeiro).</summary>
    public DateTime SortDate { get; set; }

    public static ResponseListItem From(SavedResponse r)
    {
        // O FormRepository já deve ter sido carregado (EnsureLoadedAsync) pela tela que chama.
        var form = MilaCollect.Services.FormRepository.Instance.GetDefinition(r.FormId);
        var blocks = Math.Max(1, form?.Blocks.Count ?? 1);
        var block = Math.Clamp(r.DraftBlockIndex, 0, blocks - 1);
        var resources = Application.Current!.Resources;

        return new ResponseListItem
        {
            Id = r.Id,
            FormId = r.FormId,
            FormTitle = form?.Title ?? "Pesquisa removida",
            RespondentName = string.IsNullOrWhiteSpace(r.RespondentName) ? "Visitante" : r.RespondentName,
            CreatedAtLabel = r.IsDraft
                ? $"atualizado em {(r.UpdatedAt ?? r.CreatedAt):dd/MM/yyyy HH:mm}"
                : r.CreatedAt.ToString("dd/MM/yyyy HH:mm"),
            IsDraft = r.IsDraft,
            CanSync = !r.IsDraft && !r.SyncedAt.HasValue,
            StatusLabel = r.IsDraft ? "Em andamento" : r.Refused ? "Recusou participar" : r.SyncedAt.HasValue ? "Sincronizada" : "Pendente",
            StatusColor = (Color)resources[r.IsDraft ? "StatusDraft" : r.Refused ? "Danger" : r.SyncedAt.HasValue ? "StatusSynced" : "StatusPending"],
            ProgressLabel = $"Bloco {block + 1} de {blocks}",
            Progress = (block + 1) / (double)blocks,
            SortDate = r.UpdatedAt ?? r.CreatedAt,
            RowTitle = (r.IsDraft ? (r.UpdatedAt ?? r.CreatedAt) : r.CreatedAt).ToString("dd/MM/yyyy HH:mm")
        };
    }
}
