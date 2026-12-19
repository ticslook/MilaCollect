using System.Net.Http.Json;
using System.Text.Json;

namespace MilaCollect.Services;

/// <summary>Resposta de GET /api/app/latest (VersionCode 0 = nada a oferecer).</summary>
public sealed record AppLatestInfo(string? VersionName, int VersionCode, string? Url, string? Size,
    string[]? Notes, int MinimumVersionCode)
{
    public bool IsMandatoryFor(int current) => MinimumVersionCode > current;
}

/// <summary>
/// Atualização do app dentro do próprio app (o APK vem do GitHub Releases, fora da Play Store):
/// consulta o servidor no máximo 1x por dia ao abrir com internet, baixa o APK com progresso, confere que é o mesmo
/// app com versionCode maior e abre o instalador do Android (a pessoa sempre confirma; o Android não deixa instalar
/// sozinho). Os dados do app continuam: é uma atualização por cima, assinada com a mesma chave.
/// </summary>
public static class AppUpdater
{
    private const string LastCheckKey = "app_update_last_check";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(20);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>versionCode instalado (no Android, AppInfo.BuildString).</summary>
    public static int CurrentCode => int.TryParse(AppInfo.Current.BuildString, out var n) ? n : 0;

    private static string UpdatesDir => Path.Combine(FileSystem.CacheDirectory, "atualizacao");

    /// <summary>
    /// Consulta a versão mais nova. Sem <paramref name="force"/>, só se passou o intervalo desde a última consulta
    /// (a obrigatória é consultada sempre). Devolve null sem internet, em erro ou se não há versão nova.
    /// </summary>
    public static async Task<AppLatestInfo?> CheckAsync(bool force, TimeSpan timeout)
    {
        if (!ApiConfig.IsConfigured || Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return null;
        var last = Preferences.Default.Get(LastCheckKey, DateTime.MinValue);
        if (!force && DateTime.UtcNow - last < CheckInterval && !MandatoryPending) return null;
        try
        {
            using var http = new HttpClient { Timeout = timeout };
            var info = await http.GetFromJsonAsync<AppLatestInfo>($"{ApiConfig.BaseUrl}/api/app/latest", Json);
            Preferences.Default.Set(LastCheckKey, DateTime.UtcNow);
            if (info is null) return null;
            MandatoryPending = info.IsMandatoryFor(CurrentCode);
            return info.VersionCode > CurrentCode && Uri.TryCreate(info.Url, UriKind.Absolute, out var u)
                   && u.Scheme == Uri.UriSchemeHttps ? info : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lembra que a última consulta pediu atualização obrigatória (consulta de novo a cada abertura).</summary>
    private static bool MandatoryPending
    {
        get => Preferences.Default.Get("app_update_mandatory", false);
        set => Preferences.Default.Set("app_update_mandatory", value);
    }

    /// <summary>Em dados móveis (sem Wi-Fi nem cabo): o aviso lembra o tamanho do download.</summary>
    public static bool OnMobileData
    {
        get
        {
            var p = Connectivity.Current.ConnectionProfiles;
            return p.Contains(ConnectionProfile.Cellular) && !p.Contains(ConnectionProfile.WiFi) && !p.Contains(ConnectionProfile.Ethernet);
        }
    }

    /// <summary>Apaga APKs já instalados ou antigos que ficaram no cache.</summary>
    public static void CleanupOld()
    {
        try
        {
            if (!Directory.Exists(UpdatesDir)) return;
            foreach (var f in Directory.GetFiles(UpdatesDir))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var code = int.TryParse(name.Split('-').LastOrDefault(), out var n) ? n : 0;
                if (code <= CurrentCode || f.EndsWith(".parte", StringComparison.Ordinal)) File.Delete(f);
            }
        }
        catch
        {
            // Só limpeza.
        }
    }

    /// <summary>Baixa o APK (progresso de 0 a 1; -1 = tamanho desconhecido). Devolve o caminho do arquivo pronto.</summary>
    public static async Task<string> DownloadAsync(AppLatestInfo info, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(UpdatesDir);
        var path = Path.Combine(UpdatesDir, $"MilaCollect-{info.VersionCode}.apk");
        if (File.Exists(path) && Validate(path, info) is null) return path;

        var temp = path + ".parte";
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using (var resp = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            if (!resp.IsSuccessStatusCode)
                throw new UpdateException($"O servidor de download respondeu {(int)resp.StatusCode}. Tente de novo mais tarde.");
            var total = resp.Content.Headers.ContentLength ?? -1;
            await using var input = await resp.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(temp);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            var lastReport = DateTime.MinValue;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                read += n;
                if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(150))
                {
                    lastReport = DateTime.UtcNow;
                    progress.Report(total > 0 ? (double)read / total : -1);
                }
            }
            if (total > 0 && read != total)
                throw new UpdateException("O download foi interrompido. Confira a internet e tente de novo.");
        }
        progress.Report(1);
        File.Move(temp, path, overwrite: true);

        if (Validate(path, info) is { } problem)
        {
            File.Delete(path);
            throw new UpdateException(problem);
        }
        return path;
    }

    /// <summary>Confere o APK baixado: mesmo pacote, versionCode maior que o instalado e mesma assinatura. Null = ok.</summary>
    public static string? Validate(string path, AppLatestInfo info)
    {
#if ANDROID
        var ctx = Platform.AppContext;
        var pm = ctx.PackageManager!;
        Android.Content.PM.PackageInfo? archive;
        try
        {
#pragma warning disable CA1422, CA1416 // APIs antigas para Android 5 a 8
            archive = OperatingSystem.IsAndroidVersionAtLeast(28)
                ? pm.GetPackageArchiveInfo(path, Android.Content.PM.PackageInfoFlags.SigningCertificates)
                : pm.GetPackageArchiveInfo(path, 0);
        }
        catch
        {
            archive = null;
        }
        if (archive is null) return "O arquivo baixado não é um APK válido. Tente de novo.";
        if (archive.PackageName != ctx.PackageName) return "O arquivo baixado não é o MilaCollect. A atualização foi cancelada.";
        long code = OperatingSystem.IsAndroidVersionAtLeast(28) ? archive.LongVersionCode : archive.VersionCode;
        if (code <= CurrentCode) return "O arquivo baixado não é mais novo que a versão instalada.";

        if (OperatingSystem.IsAndroidVersionAtLeast(28) && archive.SigningInfo is { } archiveSigning)
        {
            var installed = pm.GetPackageInfo(ctx.PackageName!, Android.Content.PM.PackageInfoFlags.SigningCertificates);
            var mine = installed?.SigningInfo?.GetApkContentsSigners()?.Select(s => Convert.ToBase64String(s.ToByteArray()!)).ToHashSet();
            var theirs = archiveSigning.GetApkContentsSigners()?.Select(s => Convert.ToBase64String(s.ToByteArray()!)).ToHashSet();
            if (mine is { Count: > 0 } && theirs is { Count: > 0 } && !mine.SetEquals(theirs))
                return "O APK novo foi assinado com outra chave e o Android não aceita instalar por cima. " +
                       "Baixe a versão nova em milacollect.com/baixar e siga as instruções de lá.";
        }
#pragma warning restore CA1422, CA1416
#endif
        return null;
    }

    /// <summary>Android 8+: o app precisa da permissão "Instalar apps desconhecidos" (uma vez).</summary>
    public static bool CanInstall
    {
        get
        {
#if ANDROID
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                return Platform.AppContext.PackageManager!.CanRequestPackageInstalls();
#endif
            return true;
        }
    }

    /// <summary>Abre a tela do Android para permitir instalar apps a partir do MilaCollect.</summary>
    public static void OpenInstallPermissionSettings()
    {
#if ANDROID
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        var ctx = Platform.CurrentActivity ?? Platform.AppContext;
        var intent = new Android.Content.Intent(Android.Provider.Settings.ActionManageUnknownAppSources,
            Android.Net.Uri.Parse("package:" + ctx.PackageName));
        if (ctx is not Android.App.Activity) intent.AddFlags(Android.Content.ActivityFlags.NewTask);
        ctx.StartActivity(intent);
#endif
    }

    /// <summary>Abre o instalador do Android com o APK baixado.</summary>
    public static void LaunchInstaller(string path)
    {
#if ANDROID
        var ctx = Platform.CurrentActivity ?? Platform.AppContext;
        Android.Net.Uri uri;
        var intent = new Android.Content.Intent(Android.Content.Intent.ActionView);
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, ctx.PackageName + ".fileProvider", new Java.IO.File(path))!;
            intent.AddFlags(Android.Content.ActivityFlags.GrantReadUriPermission);
        }
        else
        {
            // Android 5 e 6: o instalador só lê file://, e de uma pasta que ele enxerga (arquivos externos do app).
            var dir = ctx.GetExternalFilesDir(null)?.AbsolutePath ?? throw new UpdateException("Sem espaço de armazenamento para o instalador.");
            var copy = Path.Combine(dir, Path.GetFileName(path));
            File.Copy(path, copy, overwrite: true);
            uri = Android.Net.Uri.FromFile(new Java.IO.File(copy))!;
        }
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        if (ctx is not Android.App.Activity) intent.AddFlags(Android.Content.ActivityFlags.NewTask);
        ctx.StartActivity(intent);
#endif
    }
}

public sealed class UpdateException(string message) : Exception(message);
