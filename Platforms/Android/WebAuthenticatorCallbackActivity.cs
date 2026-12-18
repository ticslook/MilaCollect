using Android.App;
using Android.Content;
using Android.Content.PM;

namespace MilaCollect;

/// <summary>
/// Recebe o redirecionamento milacollect://... ao final do login Google
/// e devolve o resultado para o WebAuthenticator.
/// </summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter(
    new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = Services.ApiConfig.CallbackScheme)]
public class WebAuthenticatorCallbackActivity : Microsoft.Maui.Authentication.WebAuthenticatorCallbackActivity
{
}
