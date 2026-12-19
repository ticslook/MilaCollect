using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Models;
using MilaCollect.Resources.Styles;
using MilaCollect.Services;

namespace MilaCollect.Views;

public partial class MainPage : ContentPage
{
    private const int TabHome = 0, TabForms = 1, TabResponses = 2, TabMenu = 3;

    private readonly View[] _panels;
    private readonly (Microsoft.Maui.Controls.Shapes.Path Icon, Label Label)[] _tabs;
    private int _currentTab = TabHome;

    public MainPage()
    {
        InitializeComponent();

        _panels = new View[] { HomePanel, FormsPanel, ResponsesPanel, MenuPanel };
        _tabs = new[]
        {
            (TabHomeIcon, TabHomeLabel),
            (TabFormsIcon, TabFormsLabel),
            (TabResponsesIcon, TabResponsesLabel),
            (TabMenuIcon, TabMenuLabel),
        };

        VersionLabel.Text = $"MilaCollect · versão {AppInfo.Current.VersionString}";

        AuthService.Instance.SessionChanged += (_, _) => MainThread.BeginInvokeOnMainThread(UpdateSession);
        IncomingFiles.Arrived += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await OpenIncomingFileAsync());
        FormUpdates.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await LoadResponsesAsync());
        ApplyTabColors();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        UpdateSession();
        await FormRepository.Instance.EnsureLoadedAsync();
        await LoadResponsesAsync();
        await OpenIncomingFileAsync();
        _ = TryAutoSyncAsync();
        _ = CheckFormUpdatesAsync();
        _ = CheckAppUpdateAsync();
    }

    private static bool _appUpdateTried;
    private static AppLatestInfo? _pendingAppUpdate;

    /// <summary>
    /// Versão nova do app: 1x por dia, ao abrir com internet (3 s de limite, em segundo plano). Só mostra o aviso com
    /// o Início na frente (nunca no meio de uma entrevista ou gravação); senão, guarda para a próxima vez.
    /// </summary>
    private async Task CheckAppUpdateAsync()
    {
        if (!_appUpdateTried)
        {
            _appUpdateTried = true;
            AppUpdater.CleanupOld();
            _pendingAppUpdate = await AppUpdater.CheckAsync(force: false, TimeSpan.FromSeconds(3));
        }
        if (_pendingAppUpdate is not { } info) return;
        await Task.Delay(800);
        var nav = Shell.Current?.Navigation;
        if (nav is null || nav.ModalStack.Count > 0 || nav.NavigationStack.Count > 1 || AudioRecorder.Active is not null
            || !IsVisible || Window is null) return;
        if (!info.IsMandatoryFor(AppUpdater.CurrentCode)) _pendingAppUpdate = null;
        await UpdatePage.ShowAsync(info);
    }

    /// <summary>Menu → Sobre → "Procurar atualização".</summary>
    private static async Task CheckAppUpdateNowAsync()
    {
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            await Sheets.AlertAsync("Sem internet", "Conecte-se à internet para procurar uma versão nova do app.", icon: Icons.SystemUpdate);
            return;
        }
        var info = await AppUpdater.CheckAsync(force: true, TimeSpan.FromSeconds(15));
        if (info is null)
        {
            await Sheets.AlertAsync("O app está atualizado",
                $"Você está com a versão mais nova ({AppInfo.Current.VersionString}).", icon: Icons.SystemUpdate);
            return;
        }
        await UpdatePage.ShowAsync(info);
    }

    private static bool _autoUpdateTried;

    /// <summary>
    /// Versões novas das pesquisas baixadas: selo "Nova versão" no cartão. Na 1ª vez por abertura, no Wi-Fi com a
    /// sincronização automática ligada, já baixa sozinho (menos as que têm questionário em andamento).
    /// </summary>
    private static async Task CheckFormUpdatesAsync()
    {
        if (!_autoUpdateTried && SyncService.AutoSyncOnWifi && SyncService.OnWifi && AuthService.Instance.IsSignedIn)
        {
            _autoUpdateTried = true;
            await FormUpdates.AutoUpdateAsync();
        }
        await FormUpdates.CheckAsync(timeout: TimeSpan.FromSeconds(6), minInterval: TimeSpan.FromMinutes(2));
    }

    /// <summary>Arquivo .milacollect aberto pelo "Abrir com" do Android: vai para a prévia de importação.</summary>
    private async Task OpenIncomingFileAsync()
    {
        // Usa o Shell da própria janela (Shell.Current falha se houver mais de uma janela).
        if (Window?.Page is not Shell shell) return;
        var path = IncomingFiles.Take();
        if (path is null) return;
        try
        {
            await FormActions.OpenImportFileAsync(path);
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Não foi possível abrir o arquivo", ex.Message);
        }
    }

    // Botão "voltar" do Android: de outra aba volta para o Início em vez de fechar o app.
    protected override bool OnBackButtonPressed()
    {
        if (_currentTab != TabHome)
        {
            _ = SelectTabAsync(TabHome);
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private static Color R(string key) => (Color)Application.Current!.Resources[key];

    // ===================== Sessão / cabeçalho =====================

    private void UpdateSession()
    {
        var auth = AuthService.Instance;

        if (auth.IsSignedIn)
        {
            var firstName = (auth.DisplayName ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "";

            GreetingLabel.Text = string.IsNullOrEmpty(firstName) ? "Olá!" : $"Olá, {firstName}";
            SubtitleLabel.Text = auth.Email ?? "";

            AvatarBorder.IsVisible = true;
            AvatarInitialsLabel.Text = firstName.Length > 0 ? firstName[..1].ToUpperInvariant() : "?";
            if (Uri.TryCreate(auth.PhotoUrl, UriKind.Absolute, out var photo))
            {
                AvatarImage.Source = ImageSource.FromUri(photo);
                AvatarImage.IsVisible = true;
            }
            else
            {
                AvatarImage.Source = null;
                AvatarImage.IsVisible = false;
            }

            LoginCard.IsVisible = false;
            AccountTileIcon.Data = Icons.Account;
            AccountTileLabel.Text = "Conta";
            AccountMenuIcon.Data = Icons.Logout;
            AccountMenuLabel.Text = "Sair da conta";
        }
        else
        {
            GreetingLabel.Text = "Bem-vindo(a)!";
            SubtitleLabel.Text = "Colete dados de pesquisa, mesmo sem internet.";

            AvatarBorder.IsVisible = false;
            AvatarImage.Source = null;

            LoginCard.IsVisible = true;
            AccountTileIcon.Data = Icons.Login;
            AccountTileLabel.Text = "Entrar";
            AccountMenuIcon.Data = Icons.Login;
            AccountMenuLabel.Text = "Entrar com Google";
        }
    }

    // ===================== Respostas =====================

    private async Task LoadResponsesAsync()
    {
        var saved = await DatabaseService.Instance.GetAllResponsesAsync();

        // Pesquisas (com o total de respostas de cada uma).
        var counts = saved.GroupBy(r => r.FormId).ToDictionary(g => g.Key, g => g.Count());
        var forms = FormRepository.Instance.GetAll()
            .Select(f => FormListItem.From(f, counts.GetValueOrDefault(f.Id)))
            .ToList();
        BindableLayout.SetItemsSource(HomeFormsList, forms);
        BindableLayout.SetItemsSource(FormsList, forms);

        // Rascunhos primeiro (mais recentes no topo), depois as finalizadas.
        var drafts = saved.Where(r => r.IsDraft)
                          .OrderByDescending(r => r.UpdatedAt ?? r.CreatedAt)
                          .Select(ResponseListItem.From)
                          .ToList();
        var completed = saved.Where(r => !r.IsDraft && !r.Refused).ToList();

        BindableLayout.SetItemsSource(DraftsList, drafts);
        DraftsSection.IsVisible = drafts.Count > 0;

        // Aba Respostas: um grupo (recolhível) por pesquisa.
        var groups = ResponseGroup.Build(saved, id => FormRepository.Instance.Get(id));
        if (_expandedGroups != null)
            foreach (var g in groups) g.IsExpanded = _expandedGroups.Contains(g.FormId);
        if (groups.Count == 1) groups[0].IsExpanded = true;
        _expandedGroups = groups.Where(g => g.IsExpanded).Select(g => g.FormId).ToHashSet();
        BindableLayout.SetItemsSource(ResponsesList, groups);
        EmptyResponsesCard.IsVisible = groups.Count == 0;

        var synced = completed.Count(r => r.SyncedAt.HasValue);
        TotalCountLabel.Text = completed.Count.ToString();
        SyncedCountLabel.Text = synced.ToString();
        PendingCountLabel.Text = (completed.Count - synced).ToString();
    }

    // ===================== Abas e barra inferior =====================

    private void OnTabHomeTapped(object? sender, TappedEventArgs e) => _ = SelectTabAsync(TabHome);
    private void OnTabFormsTapped(object? sender, TappedEventArgs e) => _ = SelectTabAsync(TabForms);
    private void OnTabResponsesTapped(object? sender, TappedEventArgs e) => _ = SelectTabAsync(TabResponses);
    private void OnTabMenuTapped(object? sender, TappedEventArgs e) => _ = SelectTabAsync(TabMenu);

    private async Task SelectTabAsync(int index)
    {
        if (index == _currentTab) return;

        var previous = _currentTab;
        var oldPanel = _panels[previous];
        var newPanel = _panels[index];
        _currentTab = index;

        ApplyTabColors();
        var pillTask = MovePillAsync(animate: true);

        // A nova aba entra deslizando do lado da aba tocada.
        oldPanel.IsVisible = false;
        newPanel.Opacity = 0;
        newPanel.TranslationX = index > previous ? 40 : -40;
        newPanel.IsVisible = true;

        if (index is TabResponses or TabForms) _ = LoadResponsesAsync();

        await Task.WhenAll(
            pillTask,
            newPanel.FadeToAsync(1, 220, Easing.CubicOut),
            newPanel.TranslateToAsync(0, 0, 260, Easing.CubicOut));
    }

    private void ApplyTabColors()
    {
        for (int i = 0; i < _tabs.Length; i++)
        {
            bool active = i == _currentTab;
            var color = active ? R("Green800") : R("NavInactive");
            _tabs[i].Icon.Fill = new SolidColorBrush(color);
            _tabs[i].Label.TextColor = color;
            _tabs[i].Label.FontFamily = active ? "OpenSansSemibold" : "OpenSansRegular";
        }
    }

    private void OnNavGridSizeChanged(object? sender, EventArgs e) => _ = MovePillAsync(animate: false);

    private Task MovePillAsync(bool animate)
    {
        if (NavGrid.Width <= 0) return Task.CompletedTask;

        var x = _currentTab * NavGrid.Width / _tabs.Length;
        if (!animate)
        {
            NavPill.TranslationX = x;
            return Task.CompletedTask;
        }
        return NavPill.TranslateToAsync(x, 0, 280, Easing.CubicOut);
    }

    // ===================== Ações =====================

    private async void OnFormTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not string formId) return;
        await Shell.Current.GoToAsync($"{nameof(FormIntroPage)}?formId={formId}");
    }

    // Grupos expandidos na aba Respostas (mantidos entre recargas; null = ainda não carregou).
    private HashSet<string>? _expandedGroups;

    private async void OnResponseGroupTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not ResponseGroup group) return;
        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded) _expandedGroups?.Add(group.FormId);
        else _expandedGroups?.Remove(group.FormId);

        if (sender is Grid header && header.Children.OfType<Microsoft.Maui.Controls.Shapes.Path>().LastOrDefault() is { } chevron)
            await chevron.RotateToAsync(group.IsExpanded ? 90 : 0, 180, Easing.CubicOut);
    }

    private async void OnResponseGroupSeeAllClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.CommandParameter is ResponseGroup group)
            await Shell.Current.GoToAsync($"{nameof(ResponsesListPage)}?formId={group.FormId}");
    }

    private async void OnResponseGroupSyncClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.CommandParameter is ResponseGroup group)
            await SyncNowAsync(r => r.FormId == group.FormId, "nesta pesquisa");
    }

    private async void OnResponseGroupExportClicked(object? sender, EventArgs e)
    {
        if ((sender as Button)?.CommandParameter is ResponseGroup group)
            await Shell.Current.GoToAsync($"{nameof(ExportPage)}?formId={group.FormId}");
    }

    private async void OnResponseTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not ResponseListItem item) return;
        await Shell.Current.GoToAsync($"{nameof(FormRunnerPage)}?formId={item.FormId}&responseId={item.Id}");
    }

    private async void OnFormMenuTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not string formId) return;
        if (await FormActions.ShowMenuAsync(this, formId))
            await LoadResponsesAsync();
    }

    private async void OnAddFormTapped(object? sender, TappedEventArgs e)
    {
        const string criar = "criar";
        const string importar = "importar";
        const string baixar = "baixar";

        var escolha = await Sheets.ChooseAsync("Nova pesquisa", new[]
        {
            new SheetOption(criar, "Criar no aparelho", Icons.Edit, "Monte o questionário aqui, bloco a bloco"),
            new SheetOption(importar, "Importar de arquivo", Icons.Folder, "Questionário (.milacollect) ou respostas (.milabackup)"),
            new SheetOption(baixar, "Baixar do servidor", Icons.CloudDownload, "Da sua conta, da equipe, por código ou públicas"),
        });
        switch (escolha)
        {
            case criar:
                var created = await FormRepository.Instance.CreateAsync();
                await Shell.Current.GoToAsync($"{nameof(FormEditorPage)}?formId={created.Id}&isNew=1");
                break;
            case importar:
                await FormActions.PickAndImportAsync(this);
                break;
            case baixar:
                await DownloadFromServerAsync();
                break;
        }
    }

    private async void OnSyncTapped(object? sender, TappedEventArgs e) => await SyncNowAsync();

    /// <summary>Véu de espera da tela (texto = mostrar; null = esconder).</summary>
    internal void SetBusy(string? text)
    {
        if (text is null) { SyncOverlay.IsVisible = false; return; }
        SyncStatusLabel.Text = text;
        SyncOverlay.IsVisible = true;
    }

    /// <summary>Sincroniza tudo, ou só o que passar no filtro (uma pesquisa).</summary>
    internal async Task SyncNowAsync(Func<SavedResponse, bool>? only = null, string? scope = null)
    {
        await SyncUi.RunAsync(SetBusy, only, scope);
        await LoadResponsesAsync();
    }

    private static bool _autoSyncTried;

    /// <summary>Uma vez por abertura do app: com login, Wi-Fi e respostas pendentes, sincroniza em segundo plano.</summary>
    private async Task TryAutoSyncAsync()
    {
        if (_autoSyncTried || !SyncService.AutoSyncOnWifi || !AuthService.Instance.IsSignedIn || !SyncService.OnWifi) return;
        _autoSyncTried = true;
        try
        {
            if (await SyncService.CountPendingAsync() == 0) return;
            var summary = await SyncService.RunAsync();
            if (summary is { Synced: > 0 }) await LoadResponsesAsync();
        }
        catch
        {
            // Silencioso: o botão Sincronizar mostra o motivo quando a pessoa tentar.
        }
    }

    private async void OnSettingsTapped(object? sender, TappedEventArgs e)
    {
        var auto = SyncService.AutoSyncOnWifi;
        var choice = await Sheets.ChooseAsync("Configurações", new[]
        {
            new SheetOption("aparelho", "Nome deste aparelho", Icons.SwapDevice,
                $"{DeviceIdentity.Name}  ·  coluna \"aparelho\" da planilha e transferências"),
            new SheetOption("auto", "Sincronizar sozinho no Wi-Fi", Icons.Sync,
                (auto ? "Ligado" : "Desligado") + "  ·  ao abrir o app, com login, envia as respostas pendentes"),
        });
        if (choice == "auto")
        {
            SyncService.AutoSyncOnWifi = !auto;
            await Sheets.AlertAsync("Sincronizar sozinho no Wi-Fi",
                !auto ? "Ligado: ao abrir o app no Wi-Fi, com login, as respostas pendentes são enviadas sozinhas."
                      : "Desligado: as respostas só são enviadas quando você tocar em Sincronizar.", icon: Icons.Sync);
            return;
        }
        if (choice != "aparelho") return;
        var name = await Sheets.PromptAsync("Nome deste aparelho",
            "Aparece na coluna \"aparelho\" das respostas coletadas a partir de agora e nos arquivos de transferência. Ex.: Tablet 1, Celular da Maria.",
            "Salvar", DeviceIdentity.Name, DeviceIdentity.DefaultName, 40);
        if (name is null) return;
        DeviceIdentity.Name = string.IsNullOrWhiteSpace(name) ? "" : name;
    }

    private async void OnAboutTapped(object? sender, TappedEventArgs e)
    {
        var (bytes, photos, audios) = await Task.Run(MediaService.Usage);
        var media = photos + audios == 0
            ? "Nenhuma foto ou áudio guardado."
            : $"Fotos e áudios: {MediaService.FormatBytes(bytes)} ({photos} foto(s), {audios} áudio(s)).";
        var check = await Sheets.ConfirmAsync("MilaCollect",
            "Aplicativo para coleta de dados de pesquisa em campo, mesmo sem internet.\n\n" +
            $"Versão {AppInfo.Current.VersionString}\n\n{media}", "Procurar atualização", "Fechar");
        if (check) await CheckAppUpdateNowAsync();
    }

    private async void OnLoginButtonClicked(object? sender, EventArgs e) => await EntrarComGoogleAsync();

    private async void OnAccountTapped(object? sender, TappedEventArgs e)
    {
        if (!AuthService.Instance.IsSignedIn)
        {
            await EntrarComGoogleAsync();
            return;
        }

        var confirmar = await Sheets.ConfirmAsync("Sair da conta",
            $"Conectado como {AuthService.Instance.Email}.\n\nAo sair, você continua usando o app como visitante. As respostas salvas neste aparelho não serão apagadas.",
            "Sair", icon: Icons.Logout);
        if (confirmar) await AuthService.Instance.SignOutAsync();
    }

    private static Task EntrarComGoogleAsync() => SyncUi.SignInAsync();
}
