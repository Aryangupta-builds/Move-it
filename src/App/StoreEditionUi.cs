using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

public sealed partial class MainWindow
{
    /// false = the person was told how to get administrator permission, so the tool must not start
    async Task<bool> AdminReady(StoreFeature f)
    {
        if (!StoreEdition.Allows(f)) { await Msg("Not in the Store edition", StoreEdition.Explain(f)); return false; }
        if (!StoreEdition.NeedsAdmin(f)) return true;
        if (dialogOpen) return false;
        dialogOpen = true;
        var answer = ContentDialogResult.None;
        try
        {
            answer = await new MiDialog
            {
                Title = "Administrator permission needed",
                Content = new TextBlock { Text = StoreEdition.AdminText, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = "Close Move It", CloseButtonText = "Not now", DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
        }
        finally { dialogOpen = false; }
        if (answer == ContentDialogResult.Primary) { exitRequested = true; Close(); }   // really ends Move It, not just hides it in the tray
        return false;
    }

    bool wingetDeclined;

    /// Store edition only: asked once before winget is used. askAgain = false for automatic checks, so a "no" is not asked again and again.
    async Task<bool> WingetConsent(bool askAgain = true)
    {
        if (!StoreEdition.IsStore || StoreEdition.WingetConsented) return true;
        if (dialogOpen || (wingetDeclined && !askAgain)) return false;
        dialogOpen = true;
        var answer = ContentDialogResult.None;
        try
        {
            answer = await new MiDialog
            {
                Title = "Use Windows Package Manager?",
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Move It can look up and install apps with winget, Microsoft's package manager, from its community source. The app names are sent to that source, together with your region. Continuing means you accept the source's terms.\n\nNothing is installed without your choice. Before an install you see the list with a link to each app's terms." },
                PrimaryButtonText = "Continue", CloseButtonText = "Not now", DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme
            }.ShowAsync();
        }
        finally { dialogOpen = false; }
        StoreEdition.WingetConsented = answer == ContentDialogResult.Primary;
        wingetDeclined = !StoreEdition.WingetConsented;
        return StoreEdition.WingetConsented;
    }

    /// a tool tile keeps its place in the Store edition, but explains why it is not included instead of opening
    RoutedEventHandler Gate(StoreFeature f, RoutedEventHandler real) =>
        StoreEdition.Allows(f) ? real : async (_, _) => await Msg("Not in the Store edition", StoreEdition.Explain(f));
}
