using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace MoveIt;

// After a complete migration:
//  1) FINAL CHECK: every file is compared with the other laptop (SHA-256 on both sides). Missing or different files are sent again once.
//  2) OFFER TO FREE UP THIS (OLD) LAPTOP: only when every file was verified on the new laptop, the user is asked. "No" does nothing.
//     "Yes" moves the migrated personal files to the Recycle Bin (restorable). Windows Reset is only OPENED, never started by MoveIt.
public sealed partial class MainWindow
{
    async Task<(int ok, int repaired, List<string> missing)> FinalCheckAndRepair(List<(string p, string rel)> files, IProgress<Prog> prog, CancellationToken ct)
    {
        using var to = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var link = CancellationTokenSource.CreateLinkedTokenSource(to.Token, ct);
        var verified = await Sender.FindVerified(targetIp, targetCode, files, link.Token);
        var missing = files.Where(f => !verified.Contains(f.rel)).ToList();
        if (missing.Count == 0) return (verified.Count, 0, new List<string>());

        TxStat.Text = $"Final check: {missing.Count} file(s) missing or different. Sending them again…";
        try { await Sender.Send(targetIp, targetCode, DeviceName, missing, prog, ct, null); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* the second check below tells the truth either way */ }
        TxStat.Text = "Final check: comparing again…";
        verified = await Sender.FindVerified(targetIp, targetCode, files, link.Token);
        var still = files.Where(f => !verified.Contains(f.rel)).Select(f => f.rel).ToList();
        return (verified.Count, missing.Count - still.Count, still);
    }

    static bool IsAppData(string path) =>
        path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);

    async Task OfferFreeUpOldLaptop(List<(string p, string rel)> files)
    {
        var del = files.Select(f => f.p).Where(p => !IsAppData(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (del.Count == 0) return;
        long bytes = 0; foreach (var p in del) { try { bytes += new FileInfo(p).Length; } catch { } }

        if (!await Confirm("Free up this old laptop?",
            $"All {files.Count} file(s) were verified on {targetName}.\n\nDo you want to delete the {del.Count} migrated file(s) ({Fmt(bytes)}) from THIS laptop?\n\n" +
            "• Press No and nothing is deleted.\n• Press Yes and the files go to the Recycle Bin, so you can still restore them.\n• Settings, app data and Windows itself are not touched.",
            "Yes, delete from this laptop", "No, keep everything")) return;
        if (!await Confirm("Are you sure?", $"{del.Count} file(s) will be moved to the Recycle Bin on this laptop. Check on {targetName} that your files open correctly first.", "Yes, move to Recycle Bin", "Cancel")) return;

        int failed = 0; int done = 0;
        await Task.Run(() =>
        {
            for (int i = 0; i < del.Count; i += 100)
            {
                var chunk = del.Skip(i).Take(100).ToList();
                if (RecycleBin.Delete(chunk)) done += chunk.Count; else failed += chunk.Count;
            }
        });
        await Msg(failed == 0 ? "Old laptop cleaned" : "Finished with problems",
            $"{done} file(s) were moved to the Recycle Bin." + (failed > 0 ? $"\n{failed} file(s) could not be removed (in use or protected)." : "") +
            "\nEmpty folders were left in place.");

        if (await Confirm("Make this laptop like new?",
            "Windows has its own safe tool for this: Settings → System → Recovery → Reset this PC.\n\nMoveIt only opens that screen. It never wipes the system itself. Do this only after you have checked everything on the new laptop.",
            "Open Windows Reset", "Not now"))
            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:recovery"));
    }
}

static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted; public IntPtr hNameMappings; public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    // FO_DELETE with FOF_ALLOWUNDO = Recycle Bin (never a permanent delete)
    public static bool Delete(IEnumerable<string> paths)
    {
        var op = new SHFILEOPSTRUCT { wFunc = 3, pFrom = string.Join("\0", paths) + "\0\0", fFlags = 0x40 | 0x10 | 0x4 | 0x400 };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }
}
