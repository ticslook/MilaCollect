using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using MilaCollect.Services;

namespace MilaCollect
{
    [Activity(
        Theme = "@style/Maui.SplashTheme",
        MainLauncher = true,
        // SingleTask: "Abrir com"/"Compartilhar" chega na instância já aberta (OnNewIntent), sem criar outra janela.
        LaunchMode = LaunchMode.SingleTask,
        ConfigurationChanges = ConfigChanges.ScreenSize |
                               ConfigChanges.Orientation |
                               ConfigChanges.UiMode |
                               ConfigChanges.ScreenLayout |
                               ConfigChanges.SmallestScreenSize |
                               ConfigChanges.Density,
        WindowSoftInputMode = SoftInput.AdjustResize)]
    // "Abrir com" / "Compartilhar com" para questionários (.milacollect) e transferências de respostas (.milabackup).
    [IntentFilter(new[] { Intent.ActionView },
        Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
        DataSchemes = new[] { "content", "file" },
        DataMimeTypes = new[] { "application/octet-stream", "application/json" })]
    [IntentFilter(new[] { Intent.ActionView },
        Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
        DataSchemes = new[] { "content", "file" },
        DataHost = "*",
        DataMimeType = "*/*",
        DataPathPatterns = new[] { ".*\\.milacollect", ".*\\..*\\.milacollect", ".*\\..*\\..*\\.milacollect",
                                   ".*\\.milabackup", ".*\\..*\\.milabackup", ".*\\..*\\..*\\.milabackup" })]
    // Transferência de respostas (.milabackup é um .zip).
    [IntentFilter(new[] { Intent.ActionView, Intent.ActionSend },
        Categories = new[] { Intent.CategoryDefault },
        DataMimeTypes = new[] { "application/zip", "application/x-zip-compressed" })]
    [IntentFilter(new[] { Intent.ActionSend },
        Categories = new[] { Intent.CategoryDefault },
        DataMimeTypes = new[] { "application/octet-stream", "application/json" })]
    public class MainActivity : MauiAppCompatActivity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            LightStatusBarIcons();
            HandleIncomingIntent(Intent);
        }

        protected override void OnResume()
        {
            base.OnResume();
            LightStatusBarIcons();
        }

        /// <summary>
        /// Relógio e ícones da barra de status em branco: o topo de todas as telas é verde-escuro (Green800) e, com o
        /// tema claro, o Android desenhava os ícones em preto.
        /// </summary>
        private void LightStatusBarIcons()
        {
            if (Window is null) return;
            var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(Window, Window.DecorView);
            controller.AppearanceLightStatusBars = false;
        }

        protected override void OnNewIntent(Intent? intent)
        {
            base.OnNewIntent(intent);
            HandleIncomingIntent(intent);
        }

        /// <summary>Copia o arquivo recebido para o cache e avisa o app (que abre a prévia de importação).</summary>
        private void HandleIncomingIntent(Intent? intent)
        {
            if (intent is null) return;

            Android.Net.Uri? uri = null;
            if (intent.Action == Intent.ActionView)
                uri = intent.Data;
            else if (intent.Action == Intent.ActionSend)
                uri = OperatingSystem.IsAndroidVersionAtLeast(33)
                    ? intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) as Android.Net.Uri
#pragma warning disable CA1422
                    : intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri;
#pragma warning restore CA1422
            if (uri is null) return;

            try
            {
                var dir = Path.Combine(CacheDir!.AbsolutePath, "importar");
                Directory.CreateDirectory(dir);
                // O tipo (questionário ou transferência .zip) é reconhecido pelo conteúdo ao abrir a prévia.
                var path = Path.Combine(dir, $"recebido_{DateTime.Now:yyyyMMddHHmmss}.arquivo");

                using (var input = ContentResolver!.OpenInputStream(uri))
                using (var output = File.Create(path))
                {
                    if (input is null) return;
                    input.CopyTo(output);
                }

                // Evita reprocessar o mesmo arquivo se a Activity for recriada.
                intent.SetAction(null);
                intent.SetData(null);

                IncomingFiles.Enqueue(path);
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("MilaCollect", $"Falha ao receber arquivo: {ex.Message}");
            }
        }
    }
}
