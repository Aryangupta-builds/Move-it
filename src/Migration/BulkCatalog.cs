namespace MoveIt;

// THE one catalog of apps Move It knows by package id ("Popular apps" in "Install and restore apps"). Only ids of winget's community source.
// Everything about an app that the installer needs to know lives on its row here (BulkPlan reads it from here, there is no second list):
//   RefusesElevation: its installer refuses an administrator install, so it never runs inside the one elevated batch.
// The old laptop's own apps are NOT listed here: they come from that laptop's apps.json and use the same engine (BulkEngine).
// To change the list, edit this table. Each id is checked with winget on the person's laptop before it is installed; an id that is gone is reported, never guessed.
// NOT verified in this repository's build environment: that every id still exists and how each installer behaves in silent mode (see docs/BULK_INSTALL.md).
//   Validated: someone checked on a real PC that the id exists and the installer stays silent. NO entry is validated yet (see docs/BULK_INSTALL.md).
public sealed record CatalogApp(string Group, string Name, string Id, bool RefusesElevation = false, bool Validated = false)
{
    public BulkJob ToJob() => new() { Id = Id, Name = Name, FromCatalog = true };
}

public static class BulkCatalog
{
    // the raw table. Use All (below) to show or install: it is empty in the Store edition.
    public static readonly CatalogApp[] Entries =
    {
        new("Browsers", "Google Chrome", "Google.Chrome"),
        new("Browsers", "Mozilla Firefox", "Mozilla.Firefox"),
        new("Browsers", "Brave", "Brave.Brave"),
        new("Chat and meetings", "Discord", "Discord.Discord"),
        new("Chat and meetings", "Zoom", "Zoom.Zoom"),
        new("Chat and meetings", "Telegram", "Telegram.TelegramDesktop"),
        new("Media", "VLC media player", "VideoLAN.VLC"),
        new("Media", "Spotify", "Spotify.Spotify", RefusesElevation: true),
        new("Media", "Audacity", "Audacity.Audacity"),
        new("Media", "OBS Studio", "OBSProject.OBSStudio"),
        new("Documents and pictures", "LibreOffice", "TheDocumentFoundation.LibreOffice"),
        new("Documents and pictures", "Adobe Acrobat Reader", "Adobe.Acrobat.Reader.64-bit"),
        new("Documents and pictures", "GIMP", "GIMP.GIMP"),
        new("Documents and pictures", "Notepad++", "Notepad++.Notepad++"),
        new("Utilities", "7-Zip", "7zip.7zip"),
        new("Utilities", "Everything", "voidtools.Everything"),
        new("Utilities", "ShareX", "ShareX.ShareX"),
        new("Utilities", "PowerToys", "Microsoft.PowerToys"),
        new("Developer", "Visual Studio Code", "Microsoft.VisualStudioCode"),
        new("Developer", "Git", "Git.Git"),
        new("Developer", "Python 3.12", "Python.Python.3.12"),
        new("Developer", "Node.js LTS", "OpenJS.NodeJS.LTS"),
        new("Games", "Steam", "Valve.Steam"),
    };

    /// pure (testable): what an edition may offer. The Store edition gets nothing (policy 10.2.3), whatever view or command asks.
    public static IReadOnlyList<CatalogApp> For(bool store) => StoreEdition.CatalogShown(store) ? Entries : Array.Empty<CatalogApp>();

    /// the list every screen must use: the Popular apps of THIS edition
    public static IReadOnlyList<CatalogApp> All => For(StoreEdition.IsStore);

    /// Needs the raw table: an installer's elevation data is needed for any job, whatever offered it.
    public static CatalogApp? Find(string id) => Entries.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// pure (testable): does this package's installer refuse an administrator install? Anything not listed is caught later by winget's exit code 0x8A150056.
    public static bool RefusesElevation(string id) => Find(id)?.RefusesElevation == true;

    /// pure (testable): the problems of the table itself (empty when it is sound). Used by the self-check.
    public static List<string> Problems()
    {
        var p = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in Entries)
        {
            if (!Winget.ValidId(a.Id)) p.Add("bad id: " + a.Id);
            else if (!seen.Add(a.Id)) p.Add("double id: " + a.Id);
            if (string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Group)) p.Add("empty name or group: " + a.Id);
        }
        return p;
    }
}
