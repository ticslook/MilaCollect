using Microsoft.Maui.Controls.Shapes;
using MilaCollect.Resources.Styles;
using MilaCollect.Views;

namespace MilaCollect.Services;

/// <summary>Pede permissões no primeiro uso e explica o que fazer quando são negadas.</summary>
public static class DevicePermissions
{
    public static Task<bool> CameraAsync() => EnsureAsync<Permissions.Camera>("câmera",
        "Sem a câmera não dá para tirar a foto desta pergunta.", Icons.Camera);

    public static Task<bool> LocationAsync() => EnsureAsync<Permissions.LocationWhenInUse>("localização",
        "Sem a localização não dá para registrar as coordenadas (funciona sem internet, pelo GPS).", Icons.MyLocation);

    public static Task<bool> MicrophoneAsync() => EnsureAsync<Permissions.Microphone>("microfone",
        "Sem o microfone não dá para gravar o áudio.", Icons.Mic);

    /// <summary>Notificação da gravação da entrevista (Android 13+). Se negar, a gravação funciona igual.</summary>
    public static async Task NotificationsAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;
        try
        {
            if (await Permissions.CheckStatusAsync<Permissions.PostNotifications>() != PermissionStatus.Granted)
                await Permissions.RequestAsync<Permissions.PostNotifications>();
        }
        catch { }
    }

    private static async Task<bool> EnsureAsync<T>(string what, string why, Geometry icon) where T : Permissions.BasePermission, new()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<T>();
            if (status == PermissionStatus.Granted) return true;
            status = await Permissions.RequestAsync<T>();
            if (status == PermissionStatus.Granted) return true;
        }
        catch (Exception ex)
        {
            await Sheets.AlertAsync("Recurso indisponível", $"Não foi possível usar a {what} neste aparelho.\n\n{ex.Message}", icon: icon);
            return false;
        }

        var open = await Sheets.ConfirmAsync($"Permissão de {what} negada",
            $"{why}\n\nPara liberar, abra as configurações do app, toque em \"Permissões\" e permita a {what}.",
            "Abrir configurações", "Agora não", icon: icon);
        if (open) AppInfo.Current.ShowSettingsUI();
        return false;
    }
}
