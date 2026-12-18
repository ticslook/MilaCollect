using System.ComponentModel;

namespace MilaCollect.Models;

/// <summary>Grupo da aba Respostas: uma pesquisa e as respostas dela.</summary>
public class ResponseGroup : INotifyPropertyChanged
{
    public string FormId { get; set; } = "";
    public string Title { get; set; } = "";
    public string MetaLabel { get; set; } = "";
    public bool FormExists { get; set; }
    /// <summary>Finalizadas e recusas ainda não enviadas ao servidor.</summary>
    public int PendingCount { get; set; }
    public bool CanSync => FormExists && PendingCount > 0;
    public string SyncLabel => $"Sincronizar ({PendingCount})";
    public DateTime LatestDate { get; set; }
    public List<ResponseListItem> Items { get; set; } = new();

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ChevronRotation)));
        }
    }

    /// <summary>Chevron para a direita (recolhido) ou para baixo (expandido).</summary>
    public double ChevronRotation => IsExpanded ? 90 : 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    public static List<ResponseGroup> Build(IEnumerable<SavedResponse> responses, Func<string, LocalForm?> getForm)
    {
        var groups = new List<ResponseGroup>();
        foreach (var g in responses.GroupBy(r => r.FormId))
        {
            var form = getForm(g.Key);
            var list = g.ToList();
            var drafts = list.Count(r => r.IsDraft);
            var done = list.Where(r => !r.IsDraft).ToList();
            var pending = done.Count(r => !r.SyncedAt.HasValue);
            var refused = done.Count(r => r.Refused);
            done = done.Where(r => !r.Refused).ToList();

            var parts = new List<string>();
            if (form != null) parts.Add($"Versão {form.Version}");
            parts.Add(Plural(done.Count, "finalizada", "finalizadas"));
            if (drafts > 0) parts.Add($"{drafts} em andamento");
            if (refused > 0) parts.Add(Plural(refused, "recusa", "recusas"));
            if (pending > 0) parts.Add(Plural(pending, "pendente de sincronização", "pendentes de sincronização"));

            var items = list.Select(ResponseListItem.From)
                .OrderByDescending(i => i.IsDraft)
                .ThenByDescending(i => i.SortDate)
                .ToList();

            groups.Add(new ResponseGroup
            {
                FormId = g.Key,
                Title = form?.Title ?? "Pesquisa removida",
                FormExists = form != null,
                PendingCount = pending,
                MetaLabel = string.Join("  ·  ", parts),
                LatestDate = items.Max(i => i.SortDate),
                Items = items
            });
        }

        // Pesquisa mais ativa primeiro; respostas órfãs ("Pesquisa removida") no fim.
        groups = groups.OrderBy(x => x.FormExists ? 0 : 1).ThenByDescending(x => x.LatestDate).ToList();
        if (groups.Count > 0) groups[0].IsExpanded = true;
        return groups;
    }
}
