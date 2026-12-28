using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Spec 26: user control over the plain-TCP fallback. Default is OFF; the person must switch it on (and the receiving laptop too); the result screen always says encrypted or NOT encrypted.
public sealed partial class MainWindow
{
    // Transfer performance profile (Adaptive Transfer Intelligence): the choice is saved and used by the next transfer.
    void Perf_Changed(object s, SelectionChangedEventArgs e)
    {
        if (loadingSettings || PerfCombo == null) return;
        int i = Math.Clamp(PerfCombo.SelectedIndex, 0, 3);
        cfg.PerfMode = i; Adaptive.Selected = (PerfProfile)i; SaveSettings();
    }

    // File compression while sending (Compression.cs): Auto decides per file from measurements; the other choices fix the level (files that do not shrink are still sent as they are).
    void Compress_Changed(object s, SelectionChangedEventArgs e)
    {
        if (loadingSettings || CompressCombo == null) return;
        int i = Math.Clamp(CompressCombo.SelectedIndex, 0, 4);
        cfg.CompressMode = i; CzPolicy.Mode = (CzMode)i; SaveSettings();
    }

    void AutoResume_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.AutoResume = AutoResumeSwitch.IsOn; SaveSettings();
    }

    // Virus check before sending (MalwareGate.cs): on by default; off makes a big move faster because nothing is read an extra time.
    void VirusCheck_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.VirusCheck = VirusCheckSwitch.IsOn; MalwareGate.Enabled = cfg.VirusCheck; SaveSettings();
    }

    void Plain_Toggled(object s, RoutedEventArgs e)
    {
        if (loadingSettings) return;
        cfg.AllowPlain = PlainSwitch.IsOn; Net.AllowPlainFallback = cfg.AllowPlain; SaveSettings();
    }
}
