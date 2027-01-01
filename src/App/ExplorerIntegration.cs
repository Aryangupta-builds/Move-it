namespace MoveIt;

// Phase 10: how each File Explorer action reaches Move It in each edition, in one place (docs/store/PHASE10_EXPLORER.md has the same table).
// The Store edition never writes Explorer registry keys and never adds a Send to shortcut: its menu and its Share target are declared in the package manifest.
// Every route ends in the same three entry points of ShellShare.cs, and none of them sends, moves or deletes anything by itself.
public static class ExplorerIntegration
{
    public enum Route
    {
        InstallerRegistry,    // direct build: the installer writes the per-user (or all-users) right-click entries (Locally / Globally / Send to a device / Organize: the same four as the Store menu)
        InstallerSendTo,      // direct build: the installer's Send to shortcut
        ManifestMenu,         // Store: windows.fileExplorerContextMenus + the MoveItMenu.dll command (shellext/MoveItMenu.cpp)
        ManifestShareTarget,  // Store: windows.shareTarget, files arrive through ShareTargetIntake.cs
    }

    public record ExplorerAction(StoreFeature Feature, string Name, Route[] Direct, Route[] Store, string Opens);

    public static readonly ExplorerAction[] Actions =
    {
        new(StoreFeature.ExplorerShare,    "Share with MOVE IT > Locally / Globally", new[] { Route.InstallerRegistry }, new[] { Route.ManifestMenu }, "the sharing panel, then the link"),
        new(StoreFeature.ExplorerSend,     "Send to a device",                        new[] { Route.InstallerRegistry, Route.InstallerSendTo },  new[] { Route.ManifestMenu, Route.ManifestShareTarget }, "the question \"which device receives them?\""),
        new(StoreFeature.ExplorerOrganize, "Organize this folder",                    new[] { Route.InstallerRegistry }, new[] { Route.ManifestMenu }, "the Folder Organizer with that folder chosen"),
        new(StoreFeature.ExplorerSyncFolders, "Sync Selected Folders",                new[] { Route.InstallerRegistry }, new[] { Route.ManifestMenu }, "the Sync Setup page with the folders listed (nothing syncs until confirmed)"),
    };

    public static Route[] RoutesFor(ExplorerAction a, bool store) => store ? a.Store : a.Direct;

    /// null = consistent. Pure: used by --selftest. The Store edition must never use an installer route (no registry, no Send to shortcut), and the direct build never a manifest route.
    public static string? Check()
    {
        foreach (var a in Actions)
        {
            if (a.Store.Length == 0 || a.Direct.Length == 0) return a.Name + " has no route in one of the editions";
            if (a.Store.Any(r => r is Route.InstallerRegistry or Route.InstallerSendTo)) return a.Name + ": the Store edition must not use the installer";
            if (a.Direct.Any(r => r is Route.ManifestMenu or Route.ManifestShareTarget)) return a.Name + ": the direct build must not rely on the package manifest";
            if (StoreEdition.State(a.Feature, true) == FeatureState.NotSupported || StoreEdition.State(a.Feature, false) == FeatureState.NotSupported) return a.Name + " is switched off in the gate table";
            // a feature with a route per edition must say what it opens, and a Partial one must have an explanation
            if (a.Opens.Length < 10) return a.Name + " does not say what it opens";
            if (StoreEdition.State(a.Feature, true) == FeatureState.Partial && StoreEdition.Explain(a.Feature).Length < 40) return a.Name + " is partial but does not explain what is missing";
        }
        return null;
    }
}
