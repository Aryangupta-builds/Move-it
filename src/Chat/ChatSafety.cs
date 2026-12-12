using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MoveIt;

// Local Chat, safety numbers (Phase 4B). Two people compare a number out of band (in person, on a call) to be sure that nobody sits between the devices at pairing time.
//   number = SHA-512("moveit-safety-v1" + the two public keys in sorted order), first 60 bytes -> 12 groups of 5 digits (5 bytes mod 100000 each).
//   Sorted order means BOTH devices show the SAME number. Android uses the same rule (ChatSafety.kt).
// Marking a device as compared is only a note on this laptop (verified.json): it stores the number that was compared, so a different key never counts as compared.
// It does not make the connection stronger: the connection is always authenticated against the key saved at pairing. The number only helps check that THIS key is the right one.
public static class ChatSafety
{
    static readonly object gate = new();
    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat", "verified.json");

    public static string Number(byte[] keyA, byte[] keyB)
    {
        var (lo, hi) = keyA.AsSpan().SequenceCompareTo(keyB.AsSpan()) <= 0 ? (keyA, keyB) : (keyB, keyA);
        var head = Encoding.UTF8.GetBytes("moveit-safety-v1");
        var data = new byte[head.Length + lo.Length + hi.Length];
        head.CopyTo(data, 0); lo.CopyTo(data, head.Length); hi.CopyTo(data, head.Length + lo.Length);
        var h = SHA512.HashData(data);
        var groups = new string[12];
        for (int i = 0; i < 12; i++)
        {
            ulong v = 0;
            for (int j = 0; j < 5; j++) v = (v << 8) | h[i * 5 + j];
            groups[i] = (v % 100000UL).ToString("D5");
        }
        return string.Join(" ", groups);
    }

    /// the rule against a fixed test: the same two keys and the same expected number are in ChatSafety.kt, so a difference between the two apps is caught here, not by a person.
    public static bool SelfTest()
    {
        try
        {
            var a = Enumerable.Range(0, 91).Select(i => (byte)i).ToArray();
            var b = Enumerable.Range(0, 91).Select(i => (byte)((i * 7 + 3) % 256)).ToArray();
            return Number(a, b) == "67759 74044 55933 69802 06761 13745 73921 76323 73678 14695 47652 84333" && Number(b, a) == Number(a, b);
        }
        catch { return false; }
    }

    public static string NumberFor(ChatDevice d) => Number(ChatId.PublicKey(), ChatId.Unb64(d.PublicKey));

    static Dictionary<string, string> Load()
    {
        try
        {
            var json = ChatVault.ReadText(FilePath, "verified", "list", out var legacy);   // Phase 10A+: sealed, so the "compared" notes cannot be added by editing a text file
            if (json == null) return new();
            var d = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
            if (legacy) { try { ChatVault.WriteText(FilePath, "verified", "list", JsonSerializer.Serialize(d)); } catch { } }
            return d;
        }
        catch { return new(); }   // locked, damaged or changed: nothing counts as compared
    }

    public static bool IsVerified(ChatDevice d)
    {
        try { if (!SelfTest()) return false; lock (gate) return Load().TryGetValue(d.Id, out var n) && n == NumberFor(d); }
        catch { return false; }
    }

    public static void SetVerified(ChatDevice d, bool on)
    {
        lock (gate)
        {
            var all = Load();
            if (on) all[d.Id] = NumberFor(d); else all.Remove(d.Id);
            ChatVault.WriteText(FilePath, "verified", "list", JsonSerializer.Serialize(all));   // sealed
        }
    }

    /// called when a device is removed: its note goes with it
    public static void Forget(string id) { try { lock (gate) { var all = Load(); if (all.Remove(id)) ChatVault.WriteText(FilePath, "verified", "list", JsonSerializer.Serialize(all)); } } catch { } }
}

public sealed partial class MainWindow
{
    /// the status lines of the device card. Each sentence is only said when it is TRUE right now.
    static string ChatSecurityText(ChatDevice d)
    {
        var conn = ChatEngine.IsOnline(d.Id) ? "Connection: encrypted, and this device proved the key saved at pairing." : "Connection: none right now (a message is only sent over an encrypted connection).";
        var saved = ChatSavedText();
        string safety; try { safety = ChatSafety.IsVerified(d) ? "Verified: you compared the numbers." : "Not verified yet (Contact info > Verify this device)."; } catch { safety = "Verification: not available."; }
        return conn + "\n" + saved + "\n" + safety;
    }

    async Task ShowSafetyNumber(ChatDevice d)
    {
        if (dialogOpen) return;
        if (!ChatSafety.SelfTest()) { await Msg("Verify this device is not available", "The check of the safety-number calculation failed, so no number is shown. Please report this."); return; }
        dialogOpen = true;
        try
        {
            var n = ChatSafety.NumberFor(d).Split(' ');
            var rows = string.Join("\n", Enumerable.Range(0, 3).Select(r => string.Join("   ", n.Skip(r * 4).Take(4))));
            var verified = ChatSafety.IsVerified(d);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = rows, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 20, IsTextSelectionEnabled = true });
            panel.Children.Add(new TextBlock { Text = "Both devices must show the same number. Open Verify this device on \"" + (ChatProfiles.NameOf(d)) + "\" and compare, in person or on a call. If the numbers are identical, nobody sat between the two devices when they were paired. If they differ, remove the device and pair again.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = "Marking it only saves a note on this laptop. Connections are always checked against the key saved at pairing, with or without this note.", Style = ChatRes("MiCaption"), TextWrapping = TextWrapping.Wrap });
            var r = await new ContentDialog { PrimaryButtonStyle = ChatRes("MiPrimaryButton"), CornerRadius = new CornerRadius(14),  Title = "Verify this device", Content = panel, PrimaryButtonText = verified ? "Remove the mark" : "They match: mark as compared", CloseButtonText = "Close", XamlRoot = Content.XamlRoot, RequestedTheme = RootGrid.RequestedTheme }.ShowAsync();
            if (r == ContentDialogResult.Primary) ChatSafety.SetVerified(d, !verified);
        }
        finally { dialogOpen = false; }
    }

    static string ChatSavedText()
    {
        var t = ChatVault.Available
            ? "Saved messages are encrypted on this laptop (the key is protected by your Windows account)."
            : "Saved messages are LOCKED: the key of this Windows account could not be opened, so they are not shown and nothing new is saved.";
        var bad = ChatVault.BadFiles();
        return bad == 0 ? t : t + $" {bad} saved conversation file(s) could not be opened and were kept as .bad files in the chat folder (nothing was deleted).";
    }
}
