using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace MilaCollect.Platforms.Android;

/// <summary>
/// Serviço em primeiro plano (microfone) que mantém a gravação da entrevista ativa com a tela apagada
/// ou com outro app aberto. Mostra a notificação "Gravando a entrevista".
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMicrophone)]
public class InterviewRecordingService : Service
{
    private const string ChannelId = "gravacao_entrevista";
    private const int NotificationId = 4101;

    public static void Start(Context ctx)
    {
        var intent = new Intent(ctx, typeof(InterviewRecordingService));
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) ctx.StartForegroundService(intent);
        else ctx.StartService(intent);
    }

    public static void Stop(Context ctx) => ctx.StopService(new Intent(ctx, typeof(InterviewRecordingService)));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var manager = (NotificationManager)GetSystemService(NotificationService)!;
            if (manager.GetNotificationChannel(ChannelId) is null)
                manager.CreateNotificationChannel(new NotificationChannel(ChannelId, "Gravação da entrevista", NotificationImportance.Low)
                {
                    Description = "Aparece enquanto a entrevista está sendo gravada"
                });
        }

        var open = PackageManager!.GetLaunchIntentForPackage(PackageName!)!;
        open.SetFlags(ActivityFlags.SingleTop);
        var pending = PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var builder = OperatingSystem.IsAndroidVersionAtLeast(26) ? new Notification.Builder(this, ChannelId) : new Notification.Builder(this);
        var notification = builder
            .SetContentTitle("Gravando a entrevista")
            .SetContentText("Toque para voltar ao questionário")
            .SetSmallIcon(global::Android.Resource.Drawable.PresenceAudioOnline)
            .SetOngoing(true)
            .SetContentIntent(pending)
            .Build();

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, ForegroundService.TypeMicrophone);
        else
            StartForeground(NotificationId, notification);

        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(24)) StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy();
    }
}
