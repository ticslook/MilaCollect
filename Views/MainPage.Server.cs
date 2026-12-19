using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

/// <summary>Aba Pesquisas → Nova → "Baixar do servidor" e Menu → "Aceitar convite de equipe".</summary>
public partial class MainPage
{
    /// <summary>Roda uma operação com o véu de espera (o mesmo da sincronização).</summary>
    internal async Task<T> RunBusyAsync<T>(string text, Func<Task<T>> work)
    {
        SyncStatusLabel.Text = text;
        SyncOverlay.IsVisible = true;
        try { return await work(); }
        finally { SyncOverlay.IsVisible = false; }
    }

    /// <summary>Precisa de login: oferece entrar. Devolve true se está conectado.</summary>
    private async Task<bool> EnsureSignedInAsync(string why)
    {
        if (AuthService.Instance.IsSignedIn) return true;
        if (await Sheets.ConfirmAsync("Entre com sua conta", why, "Entrar com Google", icon: Icons.Login))
            await EntrarComGoogleAsync();
        return AuthService.Instance.IsSignedIn;
    }

    private async Task<bool> HandleServerErrorAsync(ServerFormsException ex)
    {
        if (ex.NeedsLogin)
        {
            if (await Sheets.ConfirmAsync("Entre de novo", ex.Message, "Entrar com Google", icon: Icons.Login))
                await EntrarComGoogleAsync();
            return false;
        }
        await Sheets.AlertAsync("Não foi possível concluir", ex.Message, icon: Icons.Warning);
        return false;
    }

    private async Task DownloadFromServerAsync()
    {
        if (!await EnsureSignedInAsync("Para baixar pesquisas do servidor, entre com a sua conta Google.")) return;

        const string minhas = "minhas", codigo = "codigo", convite = "convite", publicas = "publicas";
        var escolha = await Sheets.ChooseAsync("Baixar do servidor", new[]
        {
            new SheetOption(minhas, "Minhas pesquisas e equipes", Icons.CloudDownload, "As que você publicou e as das equipes de que participa"),
            new SheetOption(codigo, "Digitar o código", Icons.Code, "Ex.: CACAU-7KQ2 (aparece no site, em Compartilhar)"),
            new SheetOption(convite, "Aceitar convite de equipe", Icons.Link, "QR Code, código ou link do convite recebido"),
            new SheetOption(publicas, "Pesquisas públicas", Icons.Search, "Buscar pelo título"),
        });
        try
        {
            switch (escolha)
            {
                case minhas:
                    var lista = await RunBusyAsync("Buscando suas pesquisas…", () => ServerFormsService.ListMineAsync());
                    await PickAndDownloadAsync("Minhas pesquisas e equipes", lista,
                        "Nenhuma pesquisa na sua conta ainda. Publique uma pelo menu da pesquisa (três pontos) → \"Publicar no servidor\", ou aceite um convite.");
                    break;

                case publicas:
                    var busca = await Sheets.PromptAsync("Pesquisas públicas", "Parte do título (ou deixe em branco para ver as mais recentes).", "Buscar",
                        placeholder: "Ex.: cacau");
                    if (busca is null) return;
                    var publicasLista = await RunBusyAsync("Buscando…", () => ServerFormsService.ListPublicAsync(busca));
                    await PickAndDownloadAsync("Pesquisas públicas", publicasLista, "Nenhuma pesquisa pública encontrada.");
                    break;

                case codigo:
                    var code = await Sheets.PromptAsync("Código da pesquisa", "Peça o código a quem criou a pesquisa.", "Baixar", placeholder: "ABCD-1234", maxLength: 40);
                    if (string.IsNullOrWhiteSpace(code)) return;
                    var porCodigo = await RunBusyAsync("Baixando…", () => ServerFormsService.GetByCodeAsync(code));
                    await SaveDownloadAsync(porCodigo);
                    break;

                case convite:
                    await AcceptInviteAsync();
                    break;
            }
        }
        catch (ServerFormsException ex)
        {
            await HandleServerErrorAsync(ex);
        }
    }

    private async Task PickAndDownloadAsync(string title, List<ServerFormsService.FormSummary> lista, string empty)
    {
        if (lista.Count == 0)
        {
            await Sheets.AlertAsync(title, empty, icon: Icons.Info);
            return;
        }
        await FormRepository.Instance.EnsureLoadedAsync();
        var options = lista.Select(f =>
        {
            var local = FormRepository.Instance.Get(f.ClientFormId);
            var state = local is null ? null
                : local.Version >= f.CurrentVersion ? "No aparelho" : $"Atualizar (v{local.Version} → v{f.CurrentVersion})";
            var role = f.Role is null ? $"Pública · de {f.OwnerName}" : $"{ServerFormsService.RoleLabel(f.Role)} · de {f.OwnerName}";
            return new SheetOption(f.Id.ToString(), f.Title, Icons.Assignment, $"Versão {f.CurrentVersion} · {role}") { Badge = state };
        }).ToList();

        var chosen = await Sheets.ChooseAsync(title, options);
        if (chosen is null || !Guid.TryParse(chosen, out var id)) return;
        var download = await RunBusyAsync("Baixando…", () => ServerFormsService.GetAsync(id));
        await SaveDownloadAsync(download);
    }

    private async Task SaveDownloadAsync(ServerFormsService.FormDownload download)
    {
        var existing = FormRepository.Instance.Get(download.ClientFormId);
        if (existing is not null && existing.Version > download.Version)
        {
            await Sheets.AlertAsync("Aparelho mais novo",
                $"Este aparelho já tem a versão {existing.Version} de \"{existing.Title}\", mais nova que a do servidor ({download.Version}). " +
                (existing.IsEditable ? "Use \"Publicar no servidor\" no menu da pesquisa para enviá-la." : "Nada foi alterado."), icon: Icons.Info);
            return;
        }

        var (form, created, updated) = await ServerFormsService.SaveAsync(download);
        await LoadFormsAndRefreshAsync();
        var role = download.Role is null ? "" : $"\n\nSeu papel: {ServerFormsService.RoleLabel(download.Role)}." +
            (download.Role == ServerFormsService.Role.Interviewer ? " As respostas sincronizadas entram nesta pesquisa da equipe." : "");
        var message = created ? $"\"{form.Title}\" (versão {form.Version}) foi baixada para este aparelho.{role}"
            : updated ? $"\"{form.Title}\" foi atualizada para a versão {form.Version}. As respostas já coletadas continuam com a versão delas.{role}"
            : $"\"{form.Title}\" já está atualizada neste aparelho (versão {form.Version}).{role}";
        if (created && !form.IsEditable)
            message += "\n\nPesquisa baixada não é editável: aplique como está ou use \"Duplicar para editar\".";

        if (await Sheets.ConfirmAsync(created ? "Pesquisa baixada" : "Pesquisa no aparelho", message, "Aplicar agora", "Fechar", icon: Icons.Check))
            await Shell.Current.GoToAsync($"{nameof(FormIntroPage)}?formId={form.Id}");
    }

    private async void OnInviteTapped(object? sender, TappedEventArgs e)
    {
        if (!await EnsureSignedInAsync("Para entrar numa equipe, entre com a sua conta Google.")) return;
        try
        {
            await AcceptInviteAsync();
        }
        catch (ServerFormsException ex)
        {
            await HandleServerErrorAsync(ex);
        }
    }

    private async Task AcceptInviteAsync()
    {
        const string camera = "camera", imagem = "imagem", digitar = "digitar";
        var how = await Sheets.ChooseAsync("Aceitar convite", new[]
        {
            new SheetOption(camera, "Ler QR Code", Icons.QrScan, "Tire uma foto do QR Code do convite (tela do site ou papel)"),
            new SheetOption(imagem, "QR Code de uma imagem", Icons.Image, "Um print ou foto do QR que você recebeu"),
            new SheetOption(digitar, "Digitar o código", Icons.Edit, "Código (ABCD-1234) ou link do convite")
        }, "Peça o convite a quem criou a pesquisa: no site, Compartilhar → Equipe");
        string? code = how switch
        {
            camera => await ReadInviteQrAsync(gallery: false),
            imagem => await ReadInviteQrAsync(gallery: true),
            digitar => await Sheets.PromptAsync("Aceitar convite", "Digite o código do convite ou cole o link que você recebeu.", "Aceitar",
                placeholder: "ABCD-1234", maxLength: 200),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(code)) return;
        var accepted = await RunBusyAsync("Aceitando o convite…", () => ServerFormsService.AcceptInviteAsync(code));
        var download = await RunBusyAsync("Baixando a pesquisa…", () => ServerFormsService.GetAsync(accepted.FormId));
        await SaveDownloadAsync(download);
    }

    /// <summary>Foto (câmera ou galeria) → texto do QR Code do convite; null se cancelou ou não leu (já avisou).</summary>
    private async Task<string?> ReadInviteQrAsync(bool gallery)
    {
        FileResult? photo;
        try
        {
            if (gallery) photo = await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = "Imagem do QR Code" });
            else
            {
                if (!MediaPicker.Default.IsCaptureSupported)
                {
                    await Sheets.AlertAsync("Câmera indisponível", "Este aparelho não tem câmera disponível. Digite o código do convite.", icon: Icons.Camera);
                    return null;
                }
                if (!await DevicePermissions.CameraAsync()) return null;
                photo = await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions { Title = "QR Code do convite" });
            }
        }
        catch (PermissionException)
        {
            await DevicePermissions.CameraAsync();
            return null;
        }
        if (photo is null) return null;

        var text = await RunBusyAsync("Lendo o QR Code…", () => QrScanner.ReadAsync(photo.FullPath));
        if (text is null)
        {
            await Sheets.AlertAsync("QR Code não encontrado",
                "Não achei um QR Code na foto. Chegue mais perto, deixe o quadrado inteiro e nítido na imagem e tente de novo, " +
                "ou digite o código do convite.", icon: Icons.QrScan);
            return null;
        }
        if (!ServerFormsService.LooksLikeInvite(text))
        {
            await Sheets.AlertAsync("Não é um convite do MilaCollect",
                "O QR Code lido não é de um convite de equipe. No site, o QR do convite fica em Compartilhar → Equipe → Convites ativos.",
                icon: Icons.Warning);
            return null;
        }
        return text;
    }

    /// <summary>Recarrega as listas depois de baixar/atualizar.</summary>
    private async Task LoadFormsAndRefreshAsync() => await LoadResponsesAsync();
}
