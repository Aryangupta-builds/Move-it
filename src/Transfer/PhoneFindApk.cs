using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.Storage.Streams;

namespace MoveIt;

// "Don't have the app on your phone?" on the "Looking for your phone…" screen (PhoneFindUi.cs).
// Click: a one-time server starts (ApkOneShot.cs), a QR code + short link appear. When the phone has downloaded the app, or after 3 minutes,
// the server stops, the QR disappears and the screen is the normal "Looking for your phone…" again. Click again = a new code.
// Written, NOT compiled, NOT tested on a real phone.
public sealed partial class MainWindow
{
    ApkOneShot? pfApk;

    async void PfGetApp_Click(object s, RoutedEventArgs e)
    {
        StopPfApk();
        PfApkDone.Visibility = Visibility.Collapsed;
        await OnDemandBinaries.TryEnsureCompanionApkAsync();   // see AndroidUi.LoadAndroidQr
        var srv = new ApkOneShot();
        bool started;
        try { started = srv.Start(); } catch { started = false; }
        if (!started)
        {
            await ShowPfApkPage();   // no app file in this copy (always so in the Store edition): the official download page, opened on the phone
            return;
        }
        pfApk = srv;
        srv.Finished = ok => DispatcherQueue.TryEnqueue(() =>
        {
            if (pfApk != srv) return;   // a newer code replaced this one
            pfApk = null;
            PfApkPanel.Visibility = Visibility.Collapsed;
            PfApkDone.Text = ok ? "The app was sent. Install it on the phone, open it, and this screen will find it." : "That code expired. Tap the button for a new one.";
            PfApkDone.Visibility = Visibility.Visible;
        });
        PfApkUrl.Text = srv.Url;
        PfApkNote.Text = "Works once, on this Wi-Fi, for 3 minutes. Both devices must be on the same Wi-Fi.";
        try
        {
            var png = await LogoQr.PngAsync(srv.Url, 8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms);
            if (pfApk != srv) return;
            PfApkQr.Source = bi;
            PfApkPanel.Visibility = Visibility.Visible;
        }
        catch { StopPfApk(); }
    }

    // the QR code of Move It's official download page + the Android install help. No server starts: the phone downloads from the official page itself.
    async Task ShowPfApkPage()
    {
        PfApkUrl.Text = AndroidApp.PageUrl.Replace("https://", "");
        PfApkNote.Text = AndroidApp.PageNote + "\n\n" + AndroidApp.InstallHelp;
        try
        {
            var png = await LogoQr.PngAsync(AndroidApp.PageUrl, 8);
            var ms = new InMemoryRandomAccessStream(); await ms.WriteAsync(png.AsBuffer()); ms.Seek(0);
            var bi = new BitmapImage(); await bi.SetSourceAsync(ms);
            PfApkQr.Source = bi;
            PfApkPanel.Visibility = Visibility.Visible;
        }
        catch
        {
            PfApkDone.Text = "Open " + AndroidApp.PageUrl.Replace("https://", "") + " on the phone to download the Move It app.";
            PfApkDone.Visibility = Visibility.Visible;
        }
    }

    void StopPfApk()
    {
        var srv = pfApk; pfApk = null;
        try { srv?.Stop(); } catch { }
        PfApkPanel.Visibility = Visibility.Collapsed;
    }
}
