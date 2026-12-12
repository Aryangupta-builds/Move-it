using Microsoft.UI.Xaml;

namespace MoveIt;

// Laptops that were allowed once with "Don't ask again" (see AskReceiveAsync in PairPrompt.cs). The pairing code and the encryption are still required.
// The list is by the name the sender announces, so a person who already knows the pairing code could use the same name: that is why this is a choice per laptop and can be cleared here.
public sealed partial class MainWindow
{
    const int MaxTrusted = 20;

    bool IsTrustedSender(string who) =>
        who.Length > 0 && who != "Another laptop" && !System.Net.IPAddress.TryParse(who, out _) && cfg.TrustedSenders.Any(n => string.Equals(n, who, StringComparison.OrdinalIgnoreCase));

    void TrustSender(string who)
    {
        if (who.Length == 0 || who == "Another laptop" || System.Net.IPAddress.TryParse(who, out _) || IsTrustedSender(who)) return;
        cfg.TrustedSenders.Add(who);
        while (cfg.TrustedSenders.Count > MaxTrusted) cfg.TrustedSenders.RemoveAt(0);
        SaveSettings(); RefreshTrustedUi();
    }

    void RefreshTrustedUi()
    {
        if (TrustedCaption == null || TrustedForgetBtn == null) return;
        int n = cfg.TrustedSenders.Count;
        TrustedCaption.Text = n == 0
            ? "No laptop is remembered. When a laptop asks to send you files you can tick \"Don't ask again\"."
            : "Allowed without asking: " + string.Join(", ", cfg.TrustedSenders) + ". They still need the pairing code.";
        TrustedForgetBtn.IsEnabled = n > 0;
    }

    void TrustedForget_Click(object s, RoutedEventArgs e)
    {
        cfg.TrustedSenders.Clear(); SaveSettings(); RefreshTrustedUi();
    }
}
