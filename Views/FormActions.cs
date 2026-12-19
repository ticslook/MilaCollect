using MilaCollect.Resources.Styles;
using MilaCollect.Models;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>Ações do menu de uma pesquisa (cartão da lista) e importação de arquivo.</summary>
public static class FormActions
{
    /// <summary>Mostra o menu da pesquisa. Devolve true se a lista precisa ser recarregada.</summary>
    public static async Task<bool> ShowMenuAsync(Page page, string formId)
    {
        await FormRepository.Instance.EnsureLoadedAsync();
        var local = FormRepository.Instance.Get(formId);
        var form = FormRepository.Instance.GetDefinition(formId);
        if (local is null || form is null) return false;

        const string aplicar = "aplicar";
        const string editar = "editar";
        const string duplicar = "duplicar";
        const string duplicarEditar = "duplicar_editar";
        const string compartilhar = "compartilhar";
        const string exportar = "exportar";
        const string transferir = "transferir";
        const string excluir = "excluir";
        const string publicar = "publicar";
        const string sincronizar = "sincronizar";
        const string painel = "painel";
        var pendentes = await SyncUi.PendingForFormAsync(formId);

        var options = new List<SheetOption>
        {
            new(aplicar, "Aplicar", Icons.Play, "Começar uma nova entrevista"),
            local.IsEditable
                ? new(editar, "Editar", Icons.Edit, "Perguntas, blocos e condições")
                : new(duplicarEditar, "Duplicar para editar", Icons.Copy, "Esta pesquisa não é editável; crie uma cópia sua"),
        };
        if (local.IsEditable) options.Add(new(duplicar, "Duplicar", Icons.Copy, "Criar uma cópia desta pesquisa"));
        options.Add(new(compartilhar, "Compartilhar questionário", Icons.Share, "Enviar o arquivo .milacollect"));
        // Publicar: a pesquisa que a pessoa pode editar (ou a embutida/importada, que vira dela no servidor).
        if (local.IsEditable || local.Origin != FormOrigin.Downloaded)
            options.Add(new(publicar, "Publicar no servidor", Icons.Upload,
                local.ServerId is null ? "Equipe, painel no site e link para responder"
                : local.PublishedVersion == local.Version ? $"Publicada (versão {local.Version}); envia de novo"
                : $"Enviar a versão {local.Version} (no servidor: {local.PublishedVersion?.ToString() ?? "outra"})"));
        // Painel do site (gráficos e respostas da equipe): pesquisa no servidor que a pessoa edita (dono/editor; o servidor confere).
        if (local.ServerId is not null && (local.IsEditable || local.Origin != FormOrigin.Downloaded))
            options.Add(new(painel, "Painel de respostas", Icons.Chart, "Gráficos e respostas da equipe, em tempo real"));
        if (pendentes > 0)
            options.Add(new(sincronizar, "Sincronizar respostas", Icons.Sync,
                pendentes == 1 ? "Enviar ao servidor a resposta pendente desta pesquisa" : $"Enviar ao servidor as {pendentes} respostas pendentes desta pesquisa"));
        options.Add(new(exportar, "Exportar respostas", Icons.Table, "Planilha XLSX ou CSV"));
        options.Add(new(transferir, "Transferir para outro aparelho", Icons.SwapDevice, "Respostas, fotos e áudios num arquivo .milabackup"));
        options.Add(new(excluir, "Excluir", Icons.Delete, local.Origin == FormOrigin.Embedded ? "Ocultar do aparelho" : "Apaga a pesquisa e as respostas") { Destructive = true });

        var choice = await Sheets.ChooseAsync(local.Title, options, $"Versão {local.Version}  ·  {local.OriginLabel}");
        switch (choice)
        {
            case aplicar:
                await Shell.Current.GoToAsync($"{nameof(FormIntroPage)}?formId={formId}");
                return false;

            case editar:
                await Shell.Current.GoToAsync($"{nameof(FormEditorPage)}?formId={formId}");
                return false;

            case duplicar:
            case duplicarEditar:
                var copy = await FormRepository.Instance.DuplicateAsync(formId);
                if (copy != null)
                    await Shell.Current.GoToAsync($"{nameof(FormEditorPage)}?formId={copy.Id}");
                return true;

            case compartilhar:
                try
                {
                    await FormFileService.ShareAsync(form);
                }
                catch (Exception ex)
                {
                    await Sheets.AlertAsync("Não foi possível compartilhar", ex.Message);
                }
                return false;

            case exportar:
                await Shell.Current.GoToAsync($"{nameof(ExportPage)}?formId={formId}");
                return false;

            case transferir:
                await TransferAsync(form);
                return false;

            case publicar:
                await PublishAsync(page, local, form);
                return true;

            case sincronizar:
                if (page is MainPage mainPage) await mainPage.SyncNowAsync(r => r.FormId == formId, "nesta pesquisa");
                else await SyncUi.RunAsync(_ => { }, r => r.FormId == formId, "nesta pesquisa");
                return true;

            case painel:
                await PainelPage.OpenAsync(local);
                return false;

            case excluir:
                return await DeleteAsync(page, local);
        }
        return false;
    }

    private static async Task PublishAsync(Page page, LocalForm local, FormDefinition form)
    {
        if (!AuthService.Instance.IsSignedIn)
        {
            await Sheets.AlertAsync("Entre com sua conta", "Para publicar, entre com a sua conta Google (Menu → Entrar).", icon: Icons.Login);
            return;
        }
        var problems = FormValidator.Validate(form);
        if (!string.IsNullOrWhiteSpace(form.Title) && FormValidator.TitleProblem(form.Title) is { } titulo) problems.Insert(0, titulo);
        if (problems.Count > 0)
        {
            await Sheets.AlertAsync("Pesquisa incompleta", "Corrija antes de publicar:\n\n• " + string.Join("\n• ", problems.Take(5)), icon: Icons.Warning);
            return;
        }
        try
        {
            Task<ServerFormsService.PublishResult> Work() => ServerFormsService.PublishAsync(local, form);
            var result = page is MainPage main ? await main.RunBusyAsync("Publicando…", Work) : await Work();
            await Sheets.AlertAsync(result.Created ? "Pesquisa publicada" : "Versão publicada",
                $"\"{local.Title}\" (versão {result.Version}) está no servidor. Código: {result.Code}.\n\n" +
                "No site (milacollect.com → Minhas pesquisas) você vê as respostas, convida a equipe e cria o link para responder pelo navegador.",
                icon: Icons.Check);
        }
        catch (ServerFormsException ex)
        {
            await Sheets.AlertAsync("Não foi possível publicar", ex.Message, icon: Icons.Warning);
        }
    }

    private static async Task<bool> DeleteAsync(Page page, LocalForm local)
    {
        var count = await DatabaseService.Instance.CountResponsesAsync(local.Id);

        // Pesquisa própria no servidor: pergunta se apaga também no site (vai para a lixeira de lá, 30 dias).
        var (server, onlyHere) = await OwnServerFormAsync(page, local);
        if (server is not null)
        {
            const string ambos = "ambos", local_ = "local";
            var noSite = server.ResponseCount == 0 ? "nenhuma resposta no site"
                : server.ResponseCount == 1 ? "1 resposta no site" : $"{server.ResponseCount} respostas no site";
            var noAparelho = count == 0 ? "nenhuma neste aparelho" : count == 1 ? "1 neste aparelho" : $"{count} neste aparelho";
            var choice = await Sheets.ChooseAsync("Apagar também no site?", new SheetOption[]
            {
                new(ambos, "Apagar no aparelho e no site", Icons.Delete,
                    "Some para a equipe, o link e a busca param. Fica 30 dias na lixeira do site, com as respostas") { Destructive = true },
                new(local_, "Só do aparelho", Icons.Assignment, "A pesquisa e as respostas continuam no site"),
            }, $"\"{local.Title}\" é sua e está no servidor: {noSite}, {noAparelho}.");
            if (choice is null) return false;
            if (count > 0 && !await Sheets.ConfirmAsync("Apagar as respostas do aparelho",
                    $"As {count} resposta(s) salvas neste aparelho (incluindo em andamento) também serão apagadas daqui. " +
                    "As que já foram sincronizadas continuam no site" + (choice == ambos ? " (na lixeira, por 30 dias)." : "."),
                    "Apagar", destructive: true, icon: Icons.Delete))
                return false;
            if (choice == ambos)
            {
                try
                {
                    Task<bool> Work() => ServerFormsService.MoveToTrashAsync(server.Id);
                    _ = page is MainPage main ? await main.RunBusyAsync("Apagando no site…", Work) : await Work();
                }
                catch (Exception ex)
                {
                    var why = ex is ServerFormsException ? ex.Message : "O servidor respondeu de um jeito inesperado. Tente de novo.";
                    await Sheets.AlertAsync("Não foi possível apagar no site", why + "\n\nNada foi apagado neste aparelho.", icon: Icons.Warning);
                    return false;
                }
            }
            await FormRepository.Instance.DeleteAsync(local.Id);
            if (choice == ambos)
                await Sheets.AlertAsync("Pesquisa apagada",
                    "Apagada do aparelho e movida para a lixeira do site. Para desfazer, entre no site (Minhas pesquisas → Lixeira) " +
                    "em até 30 dias e toque em Restaurar.", icon: Icons.Check);
            return true;
        }
        var message = count == 0
            ? $"Excluir a pesquisa \"{local.Title}\" deste aparelho?"
            : $"A pesquisa \"{local.Title}\" tem {count} resposta(s) salva(s) neste aparelho (incluindo em andamento).\n\n" +
              "Excluir a pesquisa apaga também essas respostas. Se precisar delas, use \"Exportar respostas\" ou \"Transferir para outro aparelho\" antes.";
        // Está no servidor mas não dá para apagar lá agora: diz o motivo (antes ficava calado e parecia ter apagado no site).
        if (onlyHere is not null)
            message += $"\n\nSó neste aparelho: {onlyHere} No site ela continua (milacollect.com → Minhas pesquisas → Apagar).";

        var ok = await Sheets.ConfirmAsync("Excluir pesquisa", message,
            count == 0 ? "Excluir" : "Excluir tudo", destructive: true, icon: Icons.Delete);
        if (!ok) return false;

        await FormRepository.Instance.DeleteAsync(local.Id);
        return true;
    }

    /// <summary>
    /// A pesquisa no servidor, se for da pessoa (dono). Senão, OnlyHere = por que só dá para apagar no aparelho
    /// (null quando a pesquisa nunca foi para o servidor). Procura pelo id do servidor e, se ele estiver velho,
    /// pela pesquisa da pessoa com o mesmo id do questionário.
    /// </summary>
    private static async Task<(ServerFormsService.FormSummary? Own, string? OnlyHere)> OwnServerFormAsync(Page page, LocalForm local)
    {
        var hasServerId = Guid.TryParse(local.ServerId, out var sid);
        if (!AuthService.Instance.IsSignedIn)
            return (null, hasServerId ? "você não entrou com a sua conta (Menu → Entrar)." : null);
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            return (null, hasServerId ? "sem internet agora." : null);
        List<ServerFormsService.FormSummary> mine;
        try
        {
            // 30 s: o servidor pode estar acordando.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Task<List<ServerFormsService.FormSummary>> Work() => ServerFormsService.ListMineAsync(cts.Token);
            mine = page is MainPage main ? await main.RunBusyAsync("Conferindo no site…", Work) : await Work();
        }
        catch (Exception ex)
        {
            return (null, hasServerId ? (ex is ServerFormsException ? ex.Message.TrimEnd('.') + "." : "o site não respondeu a tempo.") : null);
        }
        var byId = hasServerId ? mine.FirstOrDefault(f => f.Id == sid) : null;
        if (byId is { Role: ServerFormsService.Role.Owner }) return (byId, null);
        var byClientId = mine.FirstOrDefault(f => f.ClientFormId == local.Id && f.Role == ServerFormsService.Role.Owner);
        if (byClientId is not null) return (byClientId, null);
        if (byId is not null)
            return (null, $"no site você é {ServerFormsService.RoleLabel(byId.Role).ToLowerInvariant()} desta pesquisa, e só o dono apaga lá.");
        return (null, hasServerId ? "ela não está entre as suas pesquisas no site (pode já ter sido apagada lá ou ser de outra conta)." : null);
    }

    /// <summary>Gera o .milabackup da pesquisa e oferece compartilhar ou salvar no aparelho.</summary>
    private static async Task TransferAsync(FormDefinition form)
    {
        var count = await DatabaseService.Instance.CountResponsesAsync(form.Id);
        if (count == 0)
        {
            await Sheets.AlertAsync("Nenhuma resposta", "Esta pesquisa ainda não tem respostas neste aparelho para transferir.", icon: Icons.Info);
            return;
        }

        const string compartilhar = "compartilhar";
        const string salvar = "salvar";
        var choice = await Sheets.ChooseAsync("Transferir para outro aparelho", new[]
        {
            new SheetOption(compartilhar, "Compartilhar", Icons.Share, "WhatsApp, e-mail, Drive, Bluetooth…"),
            new SheetOption(salvar, "Salvar no aparelho", Icons.Save, "Escolha a pasta (ex.: Downloads ou um cartão)"),
        }, $"{count} resposta(s) (finalizadas, em andamento e recusas), com fotos e áudios. No outro aparelho: Pesquisas → Nova → Importar de arquivo.");
        if (choice is null) return;

        try
        {
            var (path, fileName, manifest) = await BackupService.CreateAsync(form);
            if (choice == compartilhar)
            {
                await Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = $"Respostas: {form.Title}",
                    File = new ShareFile(path, "application/zip")
                });
            }
            else
            {
                await using var stream = File.OpenRead(path);
                var saved = await CommunityToolkit.Maui.Storage.FileSaver.Default.SaveAsync(fileName, stream, CancellationToken.None);
                if (saved.IsSuccessful)
                    await Sheets.AlertAsync("Arquivo salvo",
                        $"{manifest.Respostas} resposta(s), {manifest.Fotos} foto(s) e {manifest.Audios} áudio(s) em:\n{saved.FilePath}", icon: Icons.Check);
                else if (saved.Exception is not null and not OperationCanceledException)
                    await Sheets.AlertAsync("Não foi possível salvar", saved.Exception.Message);
            }
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível gerar o arquivo", ex.Message);
        }
    }

    /// <summary>Abre a prévia certa para um arquivo recebido: transferência de respostas (.zip) ou questionário.</summary>
    public static Task OpenImportFileAsync(string path) =>
        Shell.Current.GoToAsync(BackupService.LooksLikeBackup(path)
            ? $"{nameof(BackupImportPage)}?path={Uri.EscapeDataString(path)}"
            : $"{nameof(ImportPreviewPage)}?path={Uri.EscapeDataString(path)}");

    /// <summary>Escolhe um arquivo .milacollect (questionário) ou .milabackup (respostas) e abre a prévia.</summary>
    public static async Task PickAndImportAsync(Page page)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Escolha o arquivo (.milacollect ou .milabackup)"
            });
            if (result is null) return;

            // Copia para o cache: o acesso ao arquivo original pode expirar.
            var dir = Path.Combine(FileSystem.CacheDirectory, "importar");
            Directory.CreateDirectory(dir);
            var ext = Path.GetExtension(result.FileName).ToLowerInvariant() == BackupManifest.Extension ? BackupManifest.Extension : FormFile.Extension;
            var path = Path.Combine(dir, $"import_{DateTime.Now:yyyyMMddHHmmss}{ext}");
            await using (var source = await result.OpenReadAsync())
            await using (var target = File.Create(path))
                await source.CopyToAsync(target);

            await OpenImportFileAsync(path);
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível abrir o arquivo", ex.Message);
        }
    }
}
