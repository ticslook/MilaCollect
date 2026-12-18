using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>
/// Sincronizar com mensagens: tudo, só uma pesquisa ou só uma resposta. Usado pela aba Respostas,
/// pelo menu da pesquisa e pela lista de respostas de uma pesquisa.
/// </summary>
public static class SyncUi
{
    /// <summary>Entrar com Google mostrando o resultado (mesmas mensagens do Menu → Entrar).</summary>
    public static async Task SignInAsync()
    {
        if (!ApiConfig.IsConfigured)
        {
            await Sheets.AlertAsync("Em breve",
                "O login com Google estará disponível quando o servidor do MilaCollect for publicado. Enquanto isso, use o app como visitante.");
            return;
        }
        try
        {
            if (await AuthService.Instance.SignInWithGoogleAsync())
                await Sheets.AlertAsync("Bem-vindo(a)!", $"Conectado como {AuthService.Instance.CurrentUserLabel}.");
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível entrar", ex.Message);
        }
    }

    /// <summary>
    /// Sincroniza as pendentes que passarem no filtro (null = todas). <paramref name="busy"/> mostra/esconde o véu
    /// de espera com um texto (null = esconder). <paramref name="scope"/> descreve o alvo nas mensagens
    /// ("desta pesquisa", "esta resposta").
    /// </summary>
    public static async Task RunAsync(Action<string?> busy, Func<SavedResponse, bool>? only = null, string? scope = null)
    {
        if (SyncService.IsRunning)
        {
            await Sheets.AlertAsync("Sincronizando", "A sincronização já está em andamento. Aguarde alguns instantes.", icon: Icons.Sync);
            return;
        }
        if (!AuthService.Instance.IsSignedIn)
        {
            if (await Sheets.ConfirmAsync("Entre para sincronizar",
                    "Para enviar as respostas ao servidor, entre com sua conta Google. As respostas continuam salvas neste aparelho.",
                    "Entrar com Google", icon: Icons.Login))
                await SignInAsync();
            if (!AuthService.Instance.IsSignedIn) return;
        }

        busy("Preparando…");
        SyncSummary? summary = null;
        string? failure = null;
        bool needsLogin = false;
        try
        {
            var progress = new Progress<string>(text => busy(text));
            summary = await SyncService.RunAsync(progress, only: only);
        }
        catch (SyncException ex)
        {
            failure = ex.Message;
            needsLogin = ex.NeedsLogin;
        }
        catch (Exception ex)
        {
            failure = $"Erro inesperado: {ex.Message}";
        }
        finally
        {
            busy(null);
        }

        if (failure is not null)
        {
            if (needsLogin)
            {
                if (await Sheets.ConfirmAsync("Entre de novo", failure, "Entrar com Google", icon: Icons.Login))
                    await SignInAsync();
            }
            else await Sheets.AlertAsync("Não foi possível sincronizar", failure, icon: Icons.Sync);
            return;
        }
        if (summary is null) return;

        if (summary.Pending == 0)
            await Sheets.AlertAsync("Tudo em dia",
                scope is null ? "Não há respostas pendentes: todas já estão no servidor." : $"Nada pendente {scope}: já está no servidor.",
                icon: Icons.Sync);
        else if (summary.Failed == 0)
            await Sheets.AlertAsync("Sincronização concluída",
                summary.Synced == 1 ? "1 resposta enviada ao servidor." : $"{summary.Synced} respostas enviadas ao servidor.", icon: Icons.Sync);
        else
        {
            var text = summary.Pending == 1
                ? "A resposta não foi enviada e continua pendente."
                : $"{summary.Synced} de {summary.Pending} respostas enviadas; {summary.Failed} continuam pendentes.";
            if (summary.Errors.Count > 0) text += "\n\n" + string.Join("\n", summary.Errors.Select(m => "• " + m));
            text += "\n\nTente de novo daqui a pouco; o que já foi enviado não se repete.";
            await Sheets.AlertAsync("Sincronização incompleta", text, icon: Icons.Sync);
        }
    }

    /// <summary>Quantas respostas desta pesquisa esperam sincronização.</summary>
    public static async Task<int> PendingForFormAsync(string formId) =>
        (await DatabaseService.Instance.GetAllResponsesAsync()).Count(r => r.FormId == formId && SyncService.IsPending(r));
}
