namespace MoveIt;

// The Complete PC Migration in three steps, as a small model with no UI in it (so a WinUI page, a test or a command can drive it):
//   1 Select what to transfer (Auto or Manual, one preset)   2 Connect (fastest link wins)   3 Transfer and auto-apply.
// This file decides nothing about files itself: the engines stay where they are (Scanner, MigrationPlacement, Sender, FinalCheckAndRepair,
// DesktopLook, DesktopPersonalization, BluetoothMigration, AppsRestore). It only holds the choices, the order of the steps and the numbers
// for the "Pre-Flight Decision Card". Written, NOT compiled, NOT tested.
public enum MigrationMode { Auto, Manual }
public enum MigrationPreset { CompletePc, FilesAndApps, FilesOnly, Custom }
public enum MigrationStep { Select = 1, Connect = 2, Transfer = 3 }
public enum LinkKind { Wifi = 1, Wifi5GhzOrDirect = 2, Ethernet = 3 }

// One flag per checkbox of the Complete PC page (same names as the CbXxx controls).
public sealed class MigrationChoices
{
    public bool Desktop, Documents, Downloads, Pictures, Videos, Music, Browser, Games, Dev, Apps, DesktopLook, Bluetooth;
    public bool IncludeRebuildable;                                   // node_modules-like folders: off unless the person asks (Manual mode)
    public ConflictPolicy Conflicts = ConflictPolicy.SkipIdentical;

    public static MigrationChoices For(MigrationPreset p) => p switch
    {
        MigrationPreset.CompletePc => new() { Desktop = true, Documents = true, Downloads = true, Pictures = true, Videos = true, Music = true, Browser = true, Games = true, Dev = true, Apps = true, DesktopLook = true, Bluetooth = true },
        MigrationPreset.FilesAndApps => new() { Desktop = true, Documents = true, Downloads = true, Pictures = true, Videos = true, Music = true, Apps = true },
        MigrationPreset.FilesOnly => new() { Desktop = true, Documents = true, Downloads = true, Pictures = true, Videos = true, Music = true },
        _ => new(),
    };
}

public enum ConflictPolicy { SkipIdentical, KeepBoth, ReplaceWithBackup, AskEach }

// What the Pre-Flight Decision Card shows: "what Move It decided and why".
public sealed record DecisionCard(
    MigrationMode Mode, long BytesToSend, long JunkBytesSkipped, long TargetFreeBytes, long FreeAfterBytes, bool Fits, TimeSpan? Estimate,
    int AppsAutoInstall, int AppsPortable, int AppsManual, int ManualSignIns, List<string> Warnings, List<string> Included);

public sealed class MigrationSession
{
    public MigrationMode Mode { get; private set; } = MigrationMode.Auto;
    public MigrationPreset Preset { get; private set; } = MigrationPreset.CompletePc;
    public MigrationChoices Choices { get; private set; } = MigrationChoices.For(MigrationPreset.CompletePc);
    public MigrationStep Step { get; private set; } = MigrationStep.Select;
    public LinkKind? Link { get; private set; }
    public bool Running { get; private set; }

    // Auto always means the Complete PC preset: nothing to ask. Manual starts from a preset and the person edits it (which makes it "Custom").
    public void ChooseMode(MigrationMode mode) { if (Step != MigrationStep.Select) return; Mode = mode; if (mode == MigrationMode.Auto) UsePreset(MigrationPreset.CompletePc); }
    public void UsePreset(MigrationPreset p) { if (Step != MigrationStep.Select) return; Preset = p; if (p != MigrationPreset.Custom) Choices = MigrationChoices.For(p); }
    public void Edit(Action<MigrationChoices> change) { if (Step != MigrationStep.Select || Mode == MigrationMode.Auto) return; change(Choices); Preset = MigrationPreset.Custom; }

    public bool CanContinue => Step switch
    {
        MigrationStep.Select => Choices.GetType().GetFields().Where(f => f.FieldType == typeof(bool) && f.Name != nameof(MigrationChoices.IncludeRebuildable)).Any(f => (bool)f.GetValue(Choices)!),
        MigrationStep.Connect => Link != null,
        _ => false,
    };

    public bool Next() { if (!CanContinue || Running) return false; Step = (MigrationStep)((int)Step + 1); return true; }
    public bool Back() { if (Running || Step == MigrationStep.Select) return false; Step = (MigrationStep)((int)Step - 1); return true; }
    public void Connected(LinkKind best) { Link = best; }
    public void Start() { if (Step == MigrationStep.Transfer) Running = true; }
    public void Finish() { Running = false; }

    // the fastest link wins: Ethernet, then 5 GHz / Wi-Fi Direct, then ordinary Wi-Fi
    public static LinkKind Fastest(IEnumerable<LinkKind> available) => available.DefaultIfEmpty(LinkKind.Wifi).Max();

    // Concurrency for the parallel engine from the link: a wired link keeps more chunks in flight, Wi-Fi fewer (less retransmission on a weak signal).
    public static int SuggestedParallelism(LinkKind link, int cores) => Math.Clamp(link switch { LinkKind.Ethernet => cores, LinkKind.Wifi5GhzOrDirect => cores / 2, _ => 2 }, 2, 8);

    public DecisionCard Card(long bytes, long junkBytes, long targetFree, double bytesPerSecond, int appsAuto, int appsPortable, int appsManual, int signIns)
    {
        const long Reserve = 2L * 1024 * 1024 * 1024;                  // never plan to fill the new laptop's drive to the last byte
        var warnings = new List<string>();
        long after = targetFree - bytes;
        bool fits = after >= Reserve;
        if (!fits) warnings.Add(after < 0 ? "The new laptop does not have enough free space for everything selected." : "The new laptop would be almost full (less than 2 GB left).");
        if (appsManual > 0) warnings.Add($"{appsManual} app(s) need a manual step (their own installer or a licence key).");
        var inc = new List<string>();
        void On(bool b, string s) { if (b) inc.Add(s); }
        On(Choices.Desktop || Choices.Documents || Choices.Downloads || Choices.Pictures || Choices.Videos || Choices.Music, "Personal folders");
        On(Choices.Apps, "Apps (reinstalled from winget / Microsoft Store)"); On(Choices.Browser || Choices.Dev, "Safe app settings");
        On(Choices.DesktopLook, "Desktop look and Windows personalization"); On(Choices.Bluetooth, "Bluetooth device list");
        TimeSpan? eta = bytesPerSecond > 0 ? TimeSpan.FromSeconds(bytes / bytesPerSecond) : null;
        return new DecisionCard(Mode, bytes, junkBytes, targetFree, after, fits, eta, appsAuto, appsPortable, appsManual, signIns, warnings, inc);
    }
}
