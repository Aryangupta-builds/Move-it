using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MoveIt;

// Phase 15: the ONE door to administrator rights, in both editions.
//
// Decision (docs/store/PHASE15_ADMIN_COMPANION.md): no separately installed, always-privileged companion. Every administrator step already works
// with one Windows (UAC) question after the person pressed a button, so nothing needs a companion, and a helper that stays privileged and listens
// for requests from the app would be a new way to gain administrator rights on this PC. What this file adds instead:
//  - Every elevated start goes through Start() below. No other file asks Windows for "runas" (tools/test_admin_gate.py checks this in CI).
//  - A step is a named AdminOp from a fixed list. A step that is not in the list, or whose edition does not allow it, does not start.
//  - A script must look like its step: it has to contain the commands that step needs and none of the commands it must never use (a firewall
//    removal cannot create a rule, a drive shrink cannot delete or format, nothing downloads or runs text as code, nothing switches security off).
//    This is a second lock behind the code that builds the script, not a replacement for it.
//  - A program step (powercfg) runs only the file with that name inside System32, with one of the fixed command lines.
//  - Only one administrator step at a time, so two Windows questions never stack.
//  - A short local record (step name, time, outcome; no paths, no script text) in %LOCALAPPDATA%\MoveIt\admin-actions.log, kept small.
// The Windows question itself is still the person's consent. Nothing here answers it, hides it or asks for it early.
public enum AdminOp
{
    HibernationSet,   // powercfg /hibernate on|off
    FirewallAllow,    // remove earlier Move It rules, add the one narrow rule
    FirewallRemove,   // remove Move It's own rules
    DiskShrink,       // resize ONE partition (smaller)
    DiskNewDrive,     // shrink or use free space, create ONE partition, format it
    BulkInstall,      // one batch of winget installs (direct build only)
    DriverInstall,    // Windows Update driver install (direct build only)
    DriverRestore,    // put a saved driver back (direct build only)
    DriverCleanup,    // remove old driver copies (direct build only)
}

internal sealed record AdminOpInfo(StoreFeature Feature, string[] Must, string[] MustNot, string? Program, string[] Args);

internal static class AdminGate
{
    static readonly string[] None = Array.Empty<string>();

    static readonly Dictionary<AdminOp, AdminOpInfo> Catalog = new()
    {
        [AdminOp.HibernationSet] = new(StoreFeature.Hibernation, None, None, "powercfg.exe", new[] { "/hibernate on", "/hibernate off" }),
        [AdminOp.FirewallAllow]  = new(StoreFeature.FirewallRule,
            new[] { "New-NetFirewallRule", "-Direction Inbound -Action Allow", "-RemoteAddress LocalSubnet" },
            new[] { "Disable-NetFirewall", "Set-NetFirewallRule", "Set-NetFirewallProfile" }, null, None),
        [AdminOp.FirewallRemove] = new(StoreFeature.FirewallRule,
            new[] { "Remove-NetFirewallRule" },
            new[] { "New-NetFirewallRule", "Set-NetFirewallRule", "Disable-NetFirewall" }, null, None),
        [AdminOp.DiskShrink]     = new(StoreFeature.DiskChange,
            new[] { "Resize-Partition" },
            new[] { "Remove-Partition", "Clear-Disk", "Initialize-Disk", "Format-Volume", "New-Partition", "diskpart" }, null, None),
        [AdminOp.DiskNewDrive]   = new(StoreFeature.DiskChange,
            new[] { "New-Partition", "Format-Volume" },
            new[] { "Remove-Partition", "Clear-Disk", "Initialize-Disk", "diskpart" }, null, None),
        [AdminOp.BulkInstall]    = new(StoreFeature.BulkElevation,
            new[] { "Microsoft.DesktopAppInstaller", "winget.exe" },
            new[] { "pnputil", "Format-Volume", "New-NetFirewallRule", "Resize-Partition" }, null, None),
        [AdminOp.DriverInstall]  = new(StoreFeature.DriverInstall,
            new[] { "Microsoft.Update.Session", "CreateUpdateInstaller" },
            new[] { "/delete-driver", "Format-Volume", "New-NetFirewallRule" }, null, None),
        [AdminOp.DriverRestore]  = new(StoreFeature.DriverInstall,
            new[] { "/add-driver", "Get-AuthenticodeSignature" },
            new[] { "/delete-driver", "CreateUpdateInstaller" }, null, None),
        [AdminOp.DriverCleanup]  = new(StoreFeature.DriverInstall,
            new[] { "/delete-driver" },
            new[] { "/add-driver", "CreateUpdateInstaller" }, null, None),
    };

    // Never allowed in any administrator script, whatever the step: running text as code, fetching anything from the internet, switching
    // Windows security off, changing services / scheduled tasks / accounts / boot settings, or starting another encoded PowerShell.
    static readonly Regex[] Banned =
    {
        R(@"\binvoke-expression\b"), R(@"(?<![\w\\./-])iex(?=[\s(])"),
        R(@"\binvoke-webrequest\b"), R(@"\binvoke-restmethod\b"), R(@"\bdownloadstring\b"), R(@"\bdownloadfile\b"), R(@"\bnet\.webclient\b"), R(@"\bstart-bitstransfer\b"),
        R(@"\bset-mppreference\b"), R(@"\badd-mppreference\b"), R(@"\bset-executionpolicy\b"), R(@"\bdisable-bitlocker\b"), R(@"\bdisable-netfirewallrule\b"), R(@"\bset-netfirewallprofile\b"),
        R(@"-action\s+block\b"), R(@"-remoteaddress\s+any\b"),
        R(@"\bnetsh\b"), R(@"\bbcdedit\b"), R(@"\bvssadmin\b"), R(@"\bschtasks\b"), R(@"\bregister-scheduledtask\b"),
        R(@"\bsc\.exe\b"), R(@"\bstop-service\b"), R(@"\bset-service\b"), R(@"\bnew-service\b"),
        R(@"\breg(\.exe)?\s+(add|delete|import)\b"), R(@"\bnet(\.exe)?\s+(user|localgroup)\b"),
        R(@"-encodedcommand\b"),
    };
    static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Allowed(AdminOp op) => Allowed(op, StoreEdition.IsStore);
    /// pure (testable): the edition allows the operation that this step belongs to
    public static bool Allowed(AdminOp op, bool store) => Catalog.TryGetValue(op, out var i) && StoreEdition.Allows(i.Feature, store);

    /// pure (testable): the Store feature a step belongs to (so tests can check the table stays in step with StoreEdition)
    internal static StoreFeature? FeatureOf(AdminOp op) => Catalog.TryGetValue(op, out var i) ? i.Feature : null;

    /// pure (testable): null when the script may start; otherwise a plain sentence for the person. Nothing was started either way.
    public static string? Refusal(AdminOp op, string script, bool store)
    {
        if (!Catalog.TryGetValue(op, out var i)) return "Move It does not know this administrator step. Nothing was changed.";
        if (!StoreEdition.Allows(i.Feature, store)) return StoreEdition.Explain(i.Feature) + " Nothing was changed.";
        if (i.Program != null) return "This step runs a Windows program, not a script. Nothing was changed.";
        if (string.IsNullOrWhiteSpace(script) || !ElevatedPs.Fits(script)) return "The step is empty or too long to start. Nothing was changed.";
        foreach (var m in i.Must) if (script.IndexOf(m, StringComparison.Ordinal) < 0) return "The step does not match what it was started for. Nothing was changed.";
        foreach (var n in i.MustNot) if (script.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return "The step contains a command it must never use. Nothing was changed.";
        foreach (var b in Banned) if (b.IsMatch(script)) return "The step contains a command that Move It never runs as administrator. Nothing was changed.";
        return null;
    }

    /// pure (testable): null when the program may start; the file must be that program inside the Windows system folder, with one fixed command line
    public static string? Refusal(AdminOp op, string exe, string args, bool store, string systemDir)
    {
        if (!Catalog.TryGetValue(op, out var i)) return "Move It does not know this administrator step. Nothing was changed.";
        if (!StoreEdition.Allows(i.Feature, store)) return StoreEdition.Explain(i.Feature) + " Nothing was changed.";
        if (i.Program == null) return "This step runs a script, not a program. Nothing was changed.";
        try
        {
            if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(Path.Combine(systemDir, i.Program)), StringComparison.OrdinalIgnoreCase))
                return "The step would run a program from an unexpected place. Nothing was changed.";
        }
        catch (Exception) { return "The step would run a program from an unexpected place. Nothing was changed."; }
        if (!i.Args.Contains(args, StringComparer.Ordinal)) return "The step has a command line that Move It does not use. Nothing was changed.";
        return null;
    }

    static readonly object Sync = new();
    static bool starting;
    static int activePid;
    static DateTime activeSince;

    // Only to avoid two Windows questions at once (a convenience, not a security boundary): when the state cannot be read the step is allowed.
    static bool ActiveRunning()
    {
        if (activePid == 0) return false;
        try
        {
            using var p = Process.GetProcessById(activePid);
            if (!p.HasExited && DateTime.UtcNow - activeSince < TimeSpan.FromHours(2)) return true;
        }
        catch (Exception) { }
        activePid = 0;
        return false;
    }

    /// Starts a script as administrator (the Windows question appears now). null: refused (nothing started) or Windows gave no process.
    /// Throws what Process.Start throws, so a caller still sees Win32 error 1223 when the person says no.
    public static Process? Start(AdminOp op, string script)
    {
        if (Refusal(op, script, StoreEdition.IsStore) != null) { Audit(op, "refused"); return null; }
        return Launch(op, () => ElevatedPs.Start(script));
    }

    /// Starts one Windows program from System32 as administrator, with one of the fixed command lines of that step.
    public static Process? Start(AdminOp op, string exe, string args)
    {
        if (Refusal(op, exe, args, StoreEdition.IsStore, Environment.SystemDirectory) != null) { Audit(op, "refused"); return null; }
        return Launch(op, () => new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
    }

    static Process? Launch(AdminOp op, Func<ProcessStartInfo> psi)
    {
        lock (Sync)
        {
            if (starting || ActiveRunning()) { Audit(op, "busy"); return null; }
            starting = true;
        }
        try
        {
            Process? p;
            try { p = Process.Start(psi()); }
            catch (Win32Exception w) when (w.NativeErrorCode == 1223) { Audit(op, "cancelled by the person"); throw; }
            catch (Exception) { Audit(op, "could not start"); throw; }
            lock (Sync)
            {
                if (p != null) { try { activePid = p.Id; activeSince = DateTime.UtcNow; } catch (Exception) { activePid = 0; } }
            }
            Audit(op, p == null ? "no process" : "started");
            return p;
        }
        finally { lock (Sync) starting = false; }
    }

    const long MaxLog = 64 * 1024;
    /// One line per event: UTC time, step name, outcome. No path, no script text, nothing from another device. Never throws.
    static void Audit(AdminOp op, string outcome)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Boot.Dir);
                string f = Path.Combine(Boot.Dir, "admin-actions.log");
                if (File.Exists(f) && new FileInfo(f).Length > MaxLog) File.Move(f, f + ".old", true);
                File.AppendAllText(f, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'") + " " + op + " " + outcome + "\r\n");
            }
        }
        catch (Exception) { }
    }
}
