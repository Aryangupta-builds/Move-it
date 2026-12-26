using System.Text;
using System.Text.Json;

namespace MoveIt;

// Remembers the Auto / Manual choice of the wizard on THIS laptop (the receiving laptop asks before applying when it is Manual). Written, NOT compiled, NOT tested.
public static class MigrationPrefs
{
    internal sealed class Data { public bool Manual { get; set; } public string Policy { get; set; } = ""; }
    static string PathOf => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "migration-mode.json");

    public static MigrationMode Mode
    {
        get { try { return File.Exists(PathOf) && JsonSerializer.Deserialize(File.ReadAllText(PathOf), AppJson.Default.MigrationPrefsData)?.Manual == true ? MigrationMode.Manual : MigrationMode.Auto; } catch { return MigrationMode.Auto; } }
        set { Save(value == MigrationMode.Manual, Conflicts); }
    }

    // What Manual mode does with files that already exist on the new laptop (Auto always skips identical files without asking). Default: ask.
    public static ConflictPolicy Conflicts
    {
        get { try { return File.Exists(PathOf) && Enum.TryParse<ConflictPolicy>(JsonSerializer.Deserialize(File.ReadAllText(PathOf), AppJson.Default.MigrationPrefsData)?.Policy, out var p) ? p : ConflictPolicy.AskEach; } catch { return ConflictPolicy.AskEach; } }
        set { Save(Mode == MigrationMode.Manual, value); }
    }

    static void Save(bool manual, ConflictPolicy policy)
    {
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathOf)!); File.WriteAllText(PathOf, JsonSerializer.Serialize(new Data { Manual = manual, Policy = policy.ToString() }, AppJson.Default.MigrationPrefsData), new UTF8Encoding(false)); } catch { }
    }
}
