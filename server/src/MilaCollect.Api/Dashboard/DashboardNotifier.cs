namespace MilaCollect.Api.Dashboard;

/// <summary>
/// Avisa os painéis abertos (Blazor Server) que uma pesquisa recebeu ou atualizou respostas. Fica em memória: o painel
/// não consulta o banco em intervalos (o Neon cobra por tempo ligado), só recarrega quando chega um aviso.
/// Vale para um processo só (o Render roda uma instância); com várias, cada uma só avisaria os seus painéis.
/// </summary>
public sealed class DashboardNotifier
{
    private readonly Dictionary<Guid, List<Action>> subscribers = new();
    private readonly object gate = new();

    /// <summary>Recebe os avisos da pesquisa até o retorno ser descartado. O callback roda na thread de quem gravou.</summary>
    public IDisposable Subscribe(Guid formId, Action callback)
    {
        lock (gate)
        {
            if (!subscribers.TryGetValue(formId, out var list)) subscribers[formId] = list = new();
            list.Add(callback);
        }
        return new Subscription(this, formId, callback);
    }

    public void Notify(Guid formId)
    {
        Action[] targets;
        lock (gate)
        {
            if (!subscribers.TryGetValue(formId, out var list) || list.Count == 0) return;
            targets = list.ToArray();
        }
        foreach (var t in targets)
        {
            try { t(); } catch { /* um painel com problema não atrapalha a gravação nem os outros */ }
        }
    }

    /// <summary>Quantos painéis estão ouvindo a pesquisa (para testes e diagnóstico).</summary>
    public int Count(Guid formId)
    {
        lock (gate) return subscribers.TryGetValue(formId, out var list) ? list.Count : 0;
    }

    private void Remove(Guid formId, Action callback)
    {
        lock (gate)
        {
            if (!subscribers.TryGetValue(formId, out var list)) return;
            list.Remove(callback);
            if (list.Count == 0) subscribers.Remove(formId);
        }
    }

    private sealed class Subscription(DashboardNotifier owner, Guid formId, Action callback) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) owner.Remove(formId, callback);
        }
    }
}
