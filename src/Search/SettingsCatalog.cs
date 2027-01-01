namespace MoveIt;

// Upgrade Phase 2: the settings search catalog (Windows).
// The Settings page is still read from the real screen (SettingsNav.BuildSettingsIndex), so a setting that is not on the page can never be found.
// This catalog only ADDS the words people type for a real setting ("autostart" for "Start Move It when I sign in to Windows").
// Every Title below must be the exact title text of a real setting in MainWindow.xaml; tools/test_settings_search.py fails the build checks when one is not.
// Written, NOT compiled, NOT tested on real devices.
public sealed record SettingAlias(int Section, string Title, string Words, bool Popular = false);

public static class SettingsCatalog
{
    // Section numbers are the order of SettingsSections(): 0 General, 1 Appearance, 2 Connection, 3 Transfers, 4 Backup, 5 Apps, 6 Sync, 7 System, 8 About.
    public static readonly SettingAlias[] Aliases =
    {
        new(0, "Device name", "rename computer laptop name nickname hostname other devices see", true),
        new(0, "Default save folder", "download downloads destination where received files saved location", true),
        new(0, "Open the folder when receiving finishes", "open folder after receive done finished explorer"),
        new(0, "Start Move It when I sign in to Windows", "startup autostart boot login launch with windows"),
        new(0, "Keep Move It in the system tray when I close the window", "tray background minimize close keep running", true),
        new(0, "Show Utilities on the home page", "utilities tools extra home page", true),
        new(0, "Reset to defaults", "reset restore default factory settings"),
        new(0, "MOVE IT branding", "brand logo name shared link footer"),
        new(1, "Theme", "dark light mode night appearance colour color system", true),
        new(2, "Clipboard sharing", "clipboard paste copy share text"),
        new(2, "Check connections", "network wifi firewall test problem not connecting phone"),
        new(3, "Transfer performance", "speed fast slow turbo efficiency adaptive balanced"),
        new(3, "Compress files while sending", "compression zip smaller faster less data"),
        new(3, "Safety check before sending", "malware virus scan risky safe check"),
        new(3, "Reconnect and resume automatically", "resume reconnect continue interrupted drop retry"),
        new(3, "Laptops that may send without asking", "trusted senders allow without asking forget"),
        new(3, "Allow unencrypted connection to older Move It versions", "old version encryption unencrypted legacy compatibility"),
        new(3, "Leave junk files out of transfers", "junk temp cache node_modules skip exclude"),
        new(3, "Show the file name in the progress notification", "notification privacy file name progress"),
        new(3, "Notify me when a transfer finishes", "notification alert toast finished done sound", true),
        new(4, "Back up to an external drive", "backup usb disk drive copy safe"),
        new(4, "Restore a backup", "restore recover put back backup"),
        new(5, "Update my apps automatically", "auto update apps winget upgrade"),
        new(5, "Update my drivers automatically", "auto update drivers windows update"),
        new(6, "Allow Folder Sync on this laptop", "sync folders mirror two way keep same"),
        new(6, "Sync groups (several folders)", "sync group folders explorer multiple three conflicts review pause stop one way two way watch"),
    };

    // Words shown as suggestion chips when the search box is empty and focused. Only entries marked Popular, in catalog order.
    public static IEnumerable<string> Suggestions() => Aliases.Where(a => a.Popular).Select(a => a.Words.Split(' ')[0]).Distinct().Take(6);

    // The extra words for a real setting, found by its title. "" when the catalog does not know the title (the setting is still searchable by its own text).
    public static string WordsFor(string title)
    {
        foreach (var a in Aliases) if (string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase)) return a.Words;
        return "";
    }
}
