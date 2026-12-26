using System.Runtime.InteropServices;

namespace MoveIt;

// MoveItBrain: the offline decision engine of the Complete PC Migration. It looks at BOTH laptops (DeviceCapabilities + OsMigrationProfile) and the
// person's choices, and returns a MigrationPlan in which every decision carries a short plain-English reason (the Pre-Flight Decision Card shows them).
// It decides nothing about single files: the engines stay where they are (Scanner + MigrationJunk, MigrationPlacement, Sender, FinalCheckAndRepair,
// DesktopLook, DesktopPersonalization, BluetoothMigration, AppsRestore). Everything in Plan() is pure (no I/O), so it can be tested without Windows.
// Written, NOT compiled, NOT tested.

public enum BluetoothState { Unknown = 0, NoAdapter = 1, Off = 2, On = 3 }

// What one laptop can do. Probe() only reads; nothing is changed and no permission prompt is needed.
public sealed record DeviceCapabilities(
    BluetoothState Bluetooth, bool HasBattery, int Monitors, int Dpi, string Arch, int OsBuild, Dictionary<string, long> FreeByDrive)
{
    public bool DrivesKnown { get; init; } = true;   // false = an older Move It on the other side did not list its drives
    public bool IsArm64 => Arch.Equals("Arm64", StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus { public byte AcLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SystemPowerStatus s);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern uint GetDpiForSystem();

    static DeviceCapabilities? cache; static DateTime cacheAt;
    // the probe answers the other laptop's question while it connects: kept for a minute and never longer than 3 seconds
    public static async Task<DeviceCapabilities> CachedAsync()
    {
        if (cache != null && DateTime.UtcNow - cacheAt < TimeSpan.FromMinutes(1)) return cache;
        var t = ProbeAsync(); var done = await Task.WhenAny(t, Task.Delay(3000));
        var c = done == t ? await t : new DeviceCapabilities(BluetoothState.Unknown, false, 1, 96, RuntimeInformation.OSArchitecture.ToString(), Environment.OSVersion.Version.Build, new Dictionary<string, long>());
        cache = c; cacheAt = DateTime.UtcNow; return c;
    }

    // the other laptop as MoveItBrain sees it; unknown fields stay neutral (an older Move It sends none of them)
    public static DeviceCapabilities FromPeer(PeerInfo p, DeviceCapabilities like) => new(
        p.Bt is >= 1 and <= 3 ? (BluetoothState)p.Bt : BluetoothState.Unknown, p.HasBattery, p.Monitors > 0 ? p.Monitors : like.Monitors, p.Dpi > 0 ? p.Dpi : like.Dpi,
        p.Arch != "" ? p.Arch : like.Arch, p.Build > 0 ? p.Build : like.OsBuild, ParseDrives(p)) { DrivesKnown = p.Drives != "" };

    // "C:123,D:456" (letter: free bytes). An older Move It sends none: then only the total is known and the drive letters are not guessed.
    static Dictionary<string, long> ParseDrives(PeerInfo p)
    {
        var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in p.Drives.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split(':'); if (kv.Length == 2 && kv[0].Length == 1 && char.IsAsciiLetter(kv[0][0]) && long.TryParse(kv[1], out var f)) d[kv[0].ToUpperInvariant()] = f;
        }
        if (d.Count == 0) d["C"] = p.FreeAll >= 0 ? p.FreeAll : Math.Max(0, p.FreeBytes);
        return d;
    }

    public static async Task<DeviceCapabilities> ProbeAsync()
    {
        var bt = BluetoothState.Unknown;
        try
        {
            var adapter = await Windows.Devices.Bluetooth.BluetoothAdapter.GetDefaultAsync();
            if (adapter == null) bt = BluetoothState.NoAdapter;
            else
            {
                var radio = await adapter.GetRadioAsync();
                bt = radio == null ? BluetoothState.Unknown : radio.State == Windows.Devices.Radios.RadioState.On ? BluetoothState.On : BluetoothState.Off;
            }
        }
        catch { bt = BluetoothState.Unknown; }   // cannot tell: the Bluetooth step stays available and reports its own problem
        bool battery = false;
        try { battery = GetSystemPowerStatus(out var ps) && (ps.BatteryFlag & 128) == 0 && ps.BatteryFlag != 255; } catch { }
        int monitors = 1, dpi = 96;
        try { monitors = Math.Max(1, GetSystemMetrics(80)); } catch { }       // SM_CMONITORS
        try { dpi = (int)Math.Clamp(GetDpiForSystem(), 96u, 480u); } catch { }
        var free = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var d in DriveInfo.GetDrives())
                try { if (d.DriveType == DriveType.Fixed && d.IsReady) free[d.Name.Substring(0, 1).ToUpperInvariant()] = d.AvailableFreeSpace; } catch { }
        }
        catch { }
        return new DeviceCapabilities(bt, battery, monitors, dpi, RuntimeInformation.OSArchitecture.ToString(), Environment.OSVersion.Version.Build, free);
    }
}

public enum OsGen { Win10, Win11 }
public enum OsRoute { Win10To11, Win11To11, Win10To10, Win11To10 }

// The OS matrix. Windows 11 starts at build 22000. The personalization allow-list (DesktopPersonalization) is already HKCU-only and fixed; this profile only
// decides which entries of it make sense for the pair of laptops, and lists the Windows 10 shell blobs that must NEVER be carried to Windows 11.
public sealed record OsMigrationProfile(OsGen From, OsGen To, OsRoute Route, bool CarryTaskbarAlignment, bool CarryWin11Toggles, bool CheckWingetFirst, string[] NeverCarry, string[] Notes)
{
    public static readonly string[] Win10ShellBlobs = { "Taskband", "StartMenuInit", "TaskbarSmallIcons", "TaskbarSizeMove", "StartLayout" };

    public static OsGen GenOf(int build) => build >= 22000 ? OsGen.Win11 : OsGen.Win10;

    public static OsMigrationProfile For(int fromBuild, int toBuild)
    {
        var f = GenOf(fromBuild); var t = GenOf(toBuild);
        var route = (f, t) switch { (OsGen.Win10, OsGen.Win11) => OsRoute.Win10To11, (OsGen.Win11, OsGen.Win11) => OsRoute.Win11To11, (OsGen.Win10, OsGen.Win10) => OsRoute.Win10To10, _ => OsRoute.Win11To10 };
        var notes = new List<string>();
        // winget (App Installer) is not guaranteed on older Windows 10 (1809 to 21H2, builds 17763 to 19044): check it first, fall back to the Microsoft Store
        bool oldWin10 = t == OsGen.Win10 && toBuild < 19045;
        if (oldWin10) notes.Add("This Windows 10 version may not have winget (App Installer). Move It checks first and falls back to the Microsoft Store.");
        bool taskbarAl = t == OsGen.Win11;                                // TaskbarAl exists only on Windows 11
        bool win11Parity = route == OsRoute.Win11To11;                    // Widgets / Search / Chat / Snap toggles only make sense 1:1
        switch (route)
        {
            case OsRoute.Win10To11: notes.Add("Windows 10 taskbar and Start layout data is left out on purpose (it does not work on Windows 11). Theme, accent colour, File Explorer and mouse settings are carried over."); break;
            case OsRoute.Win11To10: notes.Add("Windows 11 only settings (centred taskbar, Mica) are left out; theme, accent colour, File Explorer and mouse settings are carried over."); break;
            case OsRoute.Win11To11: notes.Add("Both laptops run Windows 11: look and taskbar settings are carried over one to one."); break;
            default: notes.Add("Both laptops run Windows 10: look settings are carried over one to one."); break;
        }
        return new OsMigrationProfile(f, t, route, taskbarAl, win11Parity, oldWin10, route == OsRoute.Win10To11 ? Win10ShellBlobs : Array.Empty<string>(), notes.ToArray());
    }

    // a registry value name that must never travel from Windows 10 to Windows 11
    public bool IsBlocked(string valueName) => NeverCarry.Any(b => b.Equals(valueName, StringComparison.OrdinalIgnoreCase));
}

public sealed record Decision(string Topic, bool Included, string Reason);

public sealed record MigrationPlan(
    List<Decision> Decisions, OsMigrationProfile Os, bool IncludeBluetooth, bool PreventSleep, bool WarnPlugIn, bool WingetFirst, bool ArchMismatch,
    bool NeedsPromptForDrives, Dictionary<string, string> DriveRemap, long JunkBytesBlocked, TimeSpan? JunkTimeSaved, string JunkBadge, bool Fits, long FreeAfterBytes, List<string> Warnings);

public sealed record BrainInput(
    MigrationMode Mode, MigrationChoices Choices, DeviceCapabilities Source, DeviceCapabilities Target, Dictionary<string, long> SourceDriveBytes,
    long BytesToSend, long JunkBytes, double BytesPerSecond, string UserName, int AppsManual);

public static class MoveItBrain
{
    const long Reserve = 2L * 1024 * 1024 * 1024;

    public static MigrationPlan Plan(BrainInput i)
    {
        var d = new List<Decision>(); var warn = new List<string>();
        var os = OsMigrationProfile.For(i.Source.OsBuild, i.Target.OsBuild);
        var c = i.Choices;

        // Zero-Junk Guarantee: Auto never sends junk; Manual shows it flagged and unticked (the scanner applies JunkRules either way).
        var badge = JunkBadge(i.JunkBytes, i.BytesPerSecond, out var saved);
        d.Add(new("Junk and caches", false, i.Mode == MigrationMode.Auto
            ? "Left out on purpose: temp files, caches, rebuildable folders, old installers and the Recycle Bin are made again by Windows or the app."
            : "Shown unticked: temp files, caches, rebuildable folders, old installers and the Recycle Bin. You can still tick one."));

        // Bluetooth gate: only when both laptops have a Bluetooth adapter
        bool bt = c.Bluetooth;
        if (c.Bluetooth && i.Source.Bluetooth == BluetoothState.NoAdapter) { bt = false; d.Add(new("Bluetooth devices", false, "Skipped: this laptop has no Bluetooth adapter.")); }
        else if (c.Bluetooth && i.Target.Bluetooth == BluetoothState.NoAdapter) { bt = false; d.Add(new("Bluetooth devices", false, "Bluetooth skipped: no adapter on the new PC.")); }
        else if (c.Bluetooth && (i.Source.Bluetooth == BluetoothState.Off || i.Target.Bluetooth == BluetoothState.Off))
        { d.Add(new("Bluetooth devices", true, "Bluetooth is turned off on one laptop. Turn it on in Windows settings, or skip this step; nothing breaks either way.")); warn.Add("Bluetooth is off on one of the laptops."); }
        else if (c.Bluetooth) d.Add(new("Bluetooth devices", true, "Only the list of paired devices is carried over (never the pairing keys). You pair them again on the new PC."));

        // OS matrix
        d.Add(new("Windows look and settings", c.DesktopLook, os.Notes[0]));
        for (int n = 1; n < os.Notes.Length; n++) d.Add(new("Windows version", true, os.Notes[n]));

        // Monitors and DPI
        if (c.DesktopLook)
        {
            if (i.Source.Monitors > i.Target.Monitors) d.Add(new("Wallpaper and icons", true, $"The old laptop had {i.Source.Monitors} screens, this one has {i.Target.Monitors}: wallpapers and icons are fitted to the screens that exist."));
            if (i.Source.Dpi != i.Target.Dpi) d.Add(new("Icon layout", true, $"Screen scale differs ({i.Source.Dpi * 100 / 96}% to {i.Target.Dpi * 100 / 96}%): desktop icon positions are scaled by resolution and scale."));
        }

        // CPU architecture for app installs
        bool arch = !i.Source.Arch.Equals(i.Target.Arch, StringComparison.OrdinalIgnoreCase);
        if (c.Apps) d.Add(new("Apps", true, arch
            ? $"The old laptop is {i.Source.Arch}, the new one is {i.Target.Arch}: only the installer that fits the new CPU is used; apps without one are listed for you."
            : "Apps are installed again from winget or the Microsoft Store (Program Files is never copied). Apps already installed here in the same or a newer version are skipped; browsers and daily apps go first." + (i.AppsManual > 0 ? $" {i.AppsManual} need a manual step." : "")));

        // Storage and drive placement
        var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); bool prompt = false;
        foreach (var kv in i.SourceDriveBytes.Where(k => !k.Key.Equals(SystemLetter(i.Source), StringComparison.OrdinalIgnoreCase)))
        {
            if (!i.Target.DrivesKnown || i.Target.FreeByDrive.ContainsKey(kv.Key)) continue;   // letters not known (older Move It): the Placement dialog asks instead
            remap[kv.Key] = Path.Combine(@"C:\Users", string.IsNullOrWhiteSpace(i.UserName) ? "User" : i.UserName, "Migrated", kv.Key);
            if (i.Mode == MigrationMode.Manual) prompt = true;
            d.Add(new($"Drive {kv.Key}:", true, i.Mode == MigrationMode.Auto
                ? $"The new laptop has no {kv.Key}: drive: its files go to {remap[kv.Key]}."
                : $"The new laptop has no {kv.Key}: drive: you choose where its files go (suggested: {remap[kv.Key]})."));
        }
        long freeTotal = i.Target.FreeByDrive.Values.DefaultIfEmpty(0).Sum();
        long freeHere = i.Target.FreeByDrive.TryGetValue(SystemLetter(i.Target), out var sysFree) ? sysFree : freeTotal;
        long after = freeHere - i.BytesToSend;
        bool fits = after >= Reserve;
        if (!fits) warn.Add(after < 0 ? "The new laptop does not have enough free space for everything selected." : "The new laptop would be almost full (less than 2 GB left).");

        // Power: a laptop must not sleep in the middle of a transfer
        bool laptop = i.Source.HasBattery || i.Target.HasBattery;
        if (laptop) d.Add(new("Power", true, "A laptop is involved: Move It keeps it awake during the transfer. Plug both laptops in."));

        return new MigrationPlan(d, os, bt, true, laptop, os.CheckWingetFirst, arch, prompt, remap, i.JunkBytes, saved, badge, fits, after, warn);
    }

    static string SystemLetter(DeviceCapabilities c) => "C";   // the Windows drive; Windows is installed on C: in practice, and the placement engine checks the real letter again

    // "MoveItBrain blocked 24.6 GB of junk and caches, saving about 18 minutes"
    public static string JunkBadge(long junkBytes, double bytesPerSecond, out TimeSpan? saved)
    {
        saved = null;
        if (junkBytes <= 0) return "No junk found.";
        string size = junkBytes >= (1L << 30) ? $"{junkBytes / (double)(1L << 30):0.#} GB" : $"{junkBytes / (double)(1L << 20):0.#} MB";
        if (bytesPerSecond > 0) saved = MigrationEstimate.Time(junkBytes, 0, bytesPerSecond);
        return $"MoveItBrain blocked {size} of junk and caches" + (saved is { } t && t.TotalSeconds >= 60 ? $", saving {MigrationEstimate.Human(t)}." : ".");
    }
}
