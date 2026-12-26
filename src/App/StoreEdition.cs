namespace MoveIt;

// The Microsoft Store edition (compile symbol STORE_BUILD, set by -p:StoreBuild=true). What each edition can do lives in ONE table, below
// (docs/store/STORE_EDITION.md mirrors it). One entry = one operation, so a risky operation never switches off a whole tool.
public enum StoreFeature
{
    AppScan,          // list the apps on this PC (read only)
    WingetInstall,    // any winget call (installing or looking up apps on this PC)
    AppUpdater,       // "Auto updater for apps" (winget upgrade)
    AutoUpdates,      // automatic app + driver updates in the background
    DriverScan,       // list devices and drivers, look for driver updates (Windows Update Agent search), open official maker pages. Read only: no install, no administrator
    DriverInstall,    // maker apps and driver installs (winget + administrator). Store: Windows Update installs the drivers, Move It only links to it
    DiskInfo,         // read the disk and partition layout
    DiskChange,       // disk shrink / new drive: the person confirms a preview, then Windows asks for administrator permission once (Phase 7, DiskRun.cs)
    Hibernation,      // hibernation file on / off: read natively, changed by Windows' own powercfg after a preview, behind the Windows administrator question (Phase 8, Hibernation.cs)
    FirewallRule,     // Windows Firewall rule: read natively, added / removed by Windows' own firewall commands after a preview, behind the Windows administrator question (Phase 9, FirewallRun.cs)
    AndroidApp,       // getting the phone app onto a phone: direct = served from this laptop; Store = QR code of the official download page, the phone downloads and installs it itself (Phase 11, AndroidApp.cs)
    ExplorerShare,    // File Explorer right-click "Share with MOVE IT > Locally / Globally". Direct: installer (registry). Store: manifest + shellext/MoveItMenu.dll (Phase 10)
    ExplorerSend,     // "Send to > Move It" (files to a laptop or phone). Direct: Send to shortcut. Store: Windows Share target + "Send to a device" in the right-click menu; no real Send to shortcut (Phase 10)
    ExplorerOrganize, // File Explorer right-click "Organize this folder": opens the Folder Organizer on that folder, nothing moves until the person previews and presses Sort now (Phase 10)
    GlobalLink,       // "Share globally" (needs the cloudflared program inside the app; Phase 13: GlobalLinkSupport checks it is there and is the pinned file before it is ever started)
    StoreSelfUpdate,  // Phase 14: Move It's own update. Store edition: asks the Microsoft Store (StoreContext), tells the person once, installs only after a button press. Direct build: GitHubUpdater does this job
    GitHubUpdater,    // downloading and starting an installer from GitHub (the Store updates the app itself)
    BulkElevation,    // one administrator prompt for a whole app list (Move It elevates PowerShell that runs winget)
}

public enum FeatureState
{
    Full,             // works as it is
    NeedsPermission,  // works after the person says yes to Windows (administrator permission)
    Partial,          // only a part of it works; Explain says which part
    NotSupported,     // not in this edition; Explain says what to do instead
}

public static class StoreEdition
{
#if STORE_BUILD
    public static bool IsStore { get; } = true;
#else
    public static bool IsStore { get; } = false;
#endif

    // operation -> (direct build, Store edition). Change a state here only when the code behind it can really run.
    // If certification rejects a tool, set its Store state to NotSupported: the tool then explains itself instead of opening.
    static readonly Dictionary<StoreFeature, (FeatureState Direct, FeatureState Store)> Table = new()
    {
        [StoreFeature.AppScan]       = (FeatureState.Full,            FeatureState.Full),
        [StoreFeature.WingetInstall] = (FeatureState.Full,            FeatureState.NeedsPermission),
        [StoreFeature.AppUpdater]    = (FeatureState.Full,            FeatureState.NeedsPermission),
        [StoreFeature.AutoUpdates]   = (FeatureState.Full,            FeatureState.NotSupported),
        [StoreFeature.DriverScan]    = (FeatureState.Full,            FeatureState.Full),   // Store: native SetupAPI list + direct Windows Update search (DriverInventory.cs, DriverWuaNative.cs), no PowerShell
        [StoreFeature.DriverInstall] = (FeatureState.NeedsPermission, FeatureState.NotSupported),
        [StoreFeature.DiskInfo]      = (FeatureState.Full,            FeatureState.Full),
        [StoreFeature.DiskChange]    = (FeatureState.NeedsPermission, FeatureState.NeedsPermission),   // Phase 7: native disk list (DiskInventory.cs), then shrink / new drive behind a preview, a backup box and the Windows administrator question. Set the Store state back to NotSupported if certification objects
        [StoreFeature.Hibernation]   = (FeatureState.NeedsPermission, FeatureState.NeedsPermission),   // Phase 8: native state read, one fixed powercfg command line as administrator, result read back. Set the Store state back to NotSupported if certification objects
        [StoreFeature.FirewallRule]  = (FeatureState.NeedsPermission, FeatureState.NeedsPermission),
        [StoreFeature.AndroidApp]    = (FeatureState.Full,            FeatureState.Partial),   // Store: no APK inside the package, no laptop-served download; the official page does it
        [StoreFeature.ExplorerShare] = (FeatureState.Full,            FeatureState.Full),      // Phase 10: Store menu is declared in the manifest, no registry write
        [StoreFeature.ExplorerSend]  = (FeatureState.Full,            FeatureState.Partial),   // Store: Share target + menu entry, but no "Send to" submenu item (a packaged app cannot add the shortcut)
        [StoreFeature.ExplorerOrganize] = (FeatureState.Full,         FeatureState.Full),
        [StoreFeature.GlobalLink]    = (FeatureState.Full,            FeatureState.Full),
        [StoreFeature.StoreSelfUpdate] = (FeatureState.Full,          FeatureState.Full),   // Phase 14 (StoreSelfUpdate.cs). In the direct build the code answers "Unsupported" and the GitHub updater is used
        [StoreFeature.GitHubUpdater] = (FeatureState.Full,            FeatureState.NotSupported),
        [StoreFeature.BulkElevation] = (FeatureState.NeedsPermission, FeatureState.NotSupported),
    };

    // In the Store edition these work only when the person started Move It with "Run as administrator". Move It never asks for it by itself.
    // Empty since Phase 9: the firewall rule now uses the same preview + one Windows administrator question as the disk and hibernation changes.
    static readonly HashSet<StoreFeature> RestartAsAdmin = new();

    // "Popular apps" in "Install and restore apps". Store policy 10.2.3 says a product must not offer to install secondary software that is not
    // developed by the publisher and does not enhance the product. A generic list of other makers' apps is that, so the Store edition does not show it.
    // The old laptop's own apps stay installable: they are what the migration moves. The Setup (direct) edition shows the list.
    public static bool ShowAppCatalog { get; } = CatalogShown(IsStore);
    /// pure (testable)
    public static bool CatalogShown(bool store) => !store;

    // About page in the Store edition: a link to the full version. Set to false if certification objects to it.
    public static bool ShowFullVersionLink { get; } = true;
    public const string FullVersionUrl = "https://github.com/Aryangupta-builds/Move-it/releases";

    public static FeatureState State(StoreFeature f) => State(f, IsStore);
    /// pure (testable). A feature missing from the table is not supported (fail closed).
    public static FeatureState State(StoreFeature f, bool store) =>
        Table.TryGetValue(f, out var s) ? (store ? s.Store : s.Direct) : FeatureState.NotSupported;

    // Store edition: true once the person agreed (this run) that Move It may use winget. winget is not asked anything before that.
    public static bool WingetConsented { get; set; }

    // The one rule every winget start goes through (certification: winget is never run before the person agreed). The direct build is not affected.
    public static bool MayRunWinget => WingetMayRun(IsStore, WingetConsented);
    /// pure (testable)
    public static bool WingetMayRun(bool store, bool consented) => !store || consented;

    public static bool Allows(StoreFeature f) => Allows(f, IsStore);
    /// pure (testable): true when the edition can run at least a part of the operation
    public static bool Allows(StoreFeature f, bool store) => State(f, store) != FeatureState.NotSupported;

    public static bool NeedsAdmin(StoreFeature f) => NeedsAdmin(f, IsStore, CleanAdmin.IsElevated);
    /// pure (testable): true when the person has to restart Move It as administrator first
    public static bool NeedsAdmin(StoreFeature f, bool store, bool elevated) => store && !elevated && RestartAsAdmin.Contains(f);

    public const string AdminText = "This needs administrator permission. Close Move It, right-click it (Start menu: More > Run as administrator) and open this again.";

    /// plain, friendly sentence for the person (never \"error\"): what is missing and what to do instead
    public static string Explain(StoreFeature f) => f switch
    {
        StoreFeature.GitHubUpdater => "The Microsoft Store keeps Move It up to date by itself, so there is nothing to check here.",
        StoreFeature.WingetInstall => "Installing programs is not available here. Open \"Install and restore apps\" to find each app in the Microsoft Store, or get it from its maker.",
        StoreFeature.BulkElevation => "The Microsoft Store edition never asks for administrator permission by itself. Installers that need it ask on their own.",
        StoreFeature.DiskChange => "Changing drives is not available here. You can use Windows Disk Management (right-click Start > Disk Management) for this.",
        StoreFeature.DriverInstall => "The Microsoft Store edition checks your drivers and links to the official sources, but does not install them. Windows Update installs drivers: open Settings > Windows Update and look under Optional updates.",
        StoreFeature.AndroidApp => "The Microsoft Store edition does not carry the phone app inside it. Scan the QR code to open the official Move It download page on your phone (it needs internet), download the app there and open it. Android asks you to allow the install.",
        StoreFeature.ExplorerSend => "The Microsoft Store edition has no \"Send to\" menu item: a Store app cannot add one. Right-click the files, choose \"Share with MOVE IT\" > \"Send to a device\", or use the Share button in File Explorer and pick Move It.",
        StoreFeature.GlobalLink => "Share globally needs the internet tunnel program that ships inside Move It, and it only starts when it is exactly the file Move It was built with. If it is missing or changed, the screen says so and \"Share locally\" still works.",
        StoreFeature.StoreSelfUpdate => "Move It asks the Microsoft Store for its own updates and installs one only after you press the button. Other programs update through the Microsoft Store itself, and drivers through Windows Update.",
        StoreFeature.Hibernation => "Move It could not change the hibernation setting here. You can use Windows instead: open Command Prompt as administrator and run \"powercfg /hibernate on\" or \"powercfg /hibernate off\".",
        _ => "This tool is not part of the Microsoft Store edition. The direct download from the Move It website has it."
    };
}
