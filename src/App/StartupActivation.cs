namespace MoveIt;

// Phase 14: was this start made by Windows signing the person in? The direct build's Run value carries "--startup". A Store (MSIX) startup task cannot pass
// arguments, so Windows reports the start as an activation of kind StartupTask instead. Both make Move It stay in the tray (when the tray is on) instead of opening a window.
public static class StartupActivation
{
    /// pure (testable)
    public static bool FromArgs(string[] args) => args.Contains("--startup");

    public static bool Detect(string[] args)
    {
        if (FromArgs(args)) return true;
#if STORE_BUILD
        try { return Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.StartupTask; }
        catch { return false; }
#else
        return false;
#endif
    }
}
