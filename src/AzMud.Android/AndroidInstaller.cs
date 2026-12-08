using Android.Content;
using Android.OS;
using AzMud.Mobile;
using Uri = Android.Net.Uri;

namespace AzMud.Droid;

/// <summary>
/// Installs a downloaded update (<see cref="AppUpdates"/>): hands the APK to Android's installer through the app's
/// FileProvider (see the manifest), which asks the user to confirm. Android lets an app do this only once its "install
/// unknown apps" switch is on; <see cref="OpenInstallPermission"/> opens it.
/// </summary>
internal sealed class AndroidInstaller(Context context) : IAppInstaller
{
    /// <summary>The FileProvider's authority (as in AndroidManifest.xml).</summary>
    private const string Authority = "com.azmud.android.updates";

    public string InstalledVersion
    {
        get
        {
            try
            {
                return context.PackageManager?.GetPackageInfo(context.PackageName!, 0)?.VersionName ?? "0";
            }
            catch (Exception)
            {
                return "0";
            }
        }
    }

    public string DownloadFolder => System.IO.Path.Combine(context.CacheDir!.AbsolutePath, "updates");

    public bool CanInstallPackages => Build.VERSION.SdkInt < BuildVersionCodes.O || context.PackageManager?.CanRequestPackageInstalls() == true;

    public void OpenInstallPermission()
    {
        var intent = new Intent(Android.Provider.Settings.ActionManageUnknownAppSources, Uri.Parse("package:" + context.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
    }

    public void Install(string apkFile)
    {
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, Authority, new Java.IO.File(apkFile));
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
        context.StartActivity(intent);
    }
}
