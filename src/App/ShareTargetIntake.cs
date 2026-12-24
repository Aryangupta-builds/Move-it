using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;

namespace MoveIt;

// Store edition: "Share" in File Explorer (and the Windows share sheet in other apps) can hand files and folders to Move It, because the package
// declares the windows.shareTarget extension (store/Package.appxmanifest.template). This is the Store edition's "Send to > Move It": a packaged app
// cannot add a real Send to shortcut, since new files under AppData are redirected into the package.
// Only files and folders that really exist on this PC are taken (StorageItems with a path). Nothing is read, copied or sent here: the paths go the same way
// as "Send to > Move It" (ShellShare.QueueShared), which asks which device receives them. The direct build is not packaged: this returns nothing there.
static class ShareTargetIntake
{
    /// how many shared items had no real path on this PC (cloud-only or virtual items), so the person is told instead of the items silently vanishing
    public static int Skipped { get; private set; }

    public static string[] Read()
    {
#if STORE_BUILD
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (activation.Kind != ExtendedActivationKind.ShareTarget || activation.Data is not ShareTargetActivatedEventArgs share) return Array.Empty<string>();
            var op = share.ShareOperation;
            var found = new List<string>();
            try
            {
                if (op.Data.Contains(StandardDataFormats.StorageItems))
                {
                    var asking = op.Data.GetStorageItemsAsync().AsTask();
                    if (asking.Wait(15000))
                        foreach (var item in asking.Result)
                        {
                            var p = item.Path;
                            if (!string.IsNullOrEmpty(p) && Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\.\") && (File.Exists(p) || Directory.Exists(p))) found.Add(p);
                            else Skipped++;
                        }
                }
            }
            finally { try { op.ReportCompleted(); } catch { } }   // always end the share: Windows keeps the sharing app waiting otherwise
            return found.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) { App.Log("Windows Share intake", ex); return Array.Empty<string>(); }
#else
        return Array.Empty<string>();
#endif
    }
}
