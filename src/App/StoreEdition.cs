namespace MoveIt;

// The Microsoft Store edition (compile symbol STORE_BUILD, set by -p:StoreBuild=true) keeps every normal feature except the ones a Store app
// may not do: act as administrator, install software, download and run other programs, or change system settings outside its own package.
// The direct build (the signed installer) keeps everything. The list of what is left out lives in ONE place: Blocked below (docs/store/STORE_EDITION.md mirrors it).
public enum StoreFeature
{
    DriverTools,      // maker apps for graphics card / keyboard / mouse / headset (winget + administrator)
    AppUpdater,       // "Auto updater for apps" (winget upgrade)
    AutoUpdates,      // automatic app + driver updates in the background
    WingetInstall,    // any winget call (installing or looking up apps on this PC)
    GlobalLink,       // "Share globally" (needs the cloudflared program)
    GitHubUpdater,    // downloading and starting an installer from GitHub (the Store updates the app itself)
    AdminActions,     // disk shrink / new drive, hibernation file: Windows administrator permission
    FirewallRule,     // netsh firewall rule: Windows asks about the firewall by itself for a Store app
}

public static class StoreEdition
{
#if STORE_BUILD
    public static bool IsStore { get; } = true;
#else
    public static bool IsStore { get; } = false;
#endif

    static readonly HashSet<StoreFeature> Blocked = new(Enum.GetValues<StoreFeature>());   // today every listed feature is left out of the Store edition

    public static bool Allows(StoreFeature f) => Allows(f, IsStore);
    /// pure (testable): the direct build allows everything; the Store edition allows what is not in Blocked
    public static bool Allows(StoreFeature f, bool store) => !store || !Blocked.Contains(f);

    /// plain, friendly sentence for the person (never "error"): what is missing and what to do instead
    public static string Explain(StoreFeature f) => f switch
    {
        StoreFeature.DriverTools => "Driver tools are not part of the Microsoft Store edition, because they need administrator permission and install other makers' programs. They are in the direct download from the Move It website. Everything else works the same.",
        StoreFeature.AppUpdater or StoreFeature.AutoUpdates or StoreFeature.WingetInstall => "Installing and updating other programs is not part of the Microsoft Store edition. Windows can do it in the Microsoft Store and in Settings. The direct download from the Move It website has this tool.",
        StoreFeature.GlobalLink => "\"Share globally\" is not part of the Microsoft Store edition, because it needs a helper program that the Store does not allow. Sharing a link on your own network works as usual. The direct download from the Move It website has the global link.",
        StoreFeature.GitHubUpdater => "The Microsoft Store keeps Move It up to date by itself, so there is nothing to check here.",
        StoreFeature.AdminActions => "This step changes Windows itself and needs administrator permission, so it is not part of the Microsoft Store edition. The direct download from the Move It website has it.",
        StoreFeature.FirewallRule => "Windows asks about the firewall by itself the first time Move It needs the network. Choose \"Private networks\" there. No extra step is needed in the Store edition.",
        _ => "This is not part of the Microsoft Store edition. The direct download from the Move It website has it."
    };
}
