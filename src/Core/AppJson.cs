using System.Text.Json;
using System.Text.Json.Serialization;

namespace MoveIt;

// Size / trimming: every JSON file Move It keeps on disk (settings, history, manifests, undo logs ...) is read and written through these
// SOURCE-GENERATED contexts, so System.Text.Json needs no run-time reflection for them and the trimmer can keep the .NET libraries small.
// Use:  JsonSerializer.Serialize(x, AppJson.Default.<Name>)   JsonSerializer.Deserialize(text, AppJson.Default.<Name>)
// Not covered on purpose: the wire frames of the transfer protocol and the small phone / web replies. They are built from anonymous objects
// (new { ok = true, ... }), which a source generator cannot describe; they stay on the reflection serializer. MoveIt.dll itself is never trimmed
// (partial trim mode only trims assemblies that opt in), so those anonymous types are kept, and MoveIt.csproj switches reflection JSON on
// explicitly for the trim experiment (a trimmed app has it OFF by default).
// Checked: all source files compile in a plain net8.0 project (no WinUI) with the generator running and zero SYSLIB1xxx diagnostics. The full WinUI build still has to be run on Windows.
// If the generator ever reports SYSLIB1xxx for a type, that type has a member it cannot see.
[JsonSerializable(typeof(string), TypeInfoPropertyName = "String")]
[JsonSerializable(typeof(string[]), TypeInfoPropertyName = "StringArray")]
[JsonSerializable(typeof(List<string>), TypeInfoPropertyName = "ListString")]
[JsonSerializable(typeof(HashSet<string>), TypeInfoPropertyName = "HashSetString")]
[JsonSerializable(typeof(Dictionary<string, string>), TypeInfoPropertyName = "DictionaryStringString")]
[JsonSerializable(typeof(DesktopPersonalization.Snapshot), TypeInfoPropertyName = "DesktopSnapshot")]
[JsonSerializable(typeof(DesktopPersonalization.UndoLog), TypeInfoPropertyName = "DesktopUndoLog")]
[JsonSerializable(typeof(BluetoothMigration.Manifest), TypeInfoPropertyName = "BluetoothManifest")]
[JsonSerializable(typeof(DesktopLook.Manifest), TypeInfoPropertyName = "LookManifest")]
[JsonSerializable(typeof(DesktopLook.AppliedLog), TypeInfoPropertyName = "LookAppliedLog")]
[JsonSerializable(typeof(MigrationPrefs.Data), TypeInfoPropertyName = "MigrationPrefsData")]
[JsonSerializable(typeof(AutoSwitchPrefs.Data), TypeInfoPropertyName = "AutoSwitchData")]
[JsonSerializable(typeof(List<SyncPair>), TypeInfoPropertyName = "ListSyncPair")]
[JsonSerializable(typeof(SyncState), TypeInfoPropertyName = "SyncStateInfo")]
[JsonSerializable(typeof(List<SyncGroup>), TypeInfoPropertyName = "ListSyncGroup")]
[JsonSerializable(typeof(SyncGroupState), TypeInfoPropertyName = "SyncGroupStateInfo")]
[JsonSerializable(typeof(List<DriverHistoryEntry>), TypeInfoPropertyName = "ListDriverHistoryEntry")]
[JsonSerializable(typeof(PendingTransfer), TypeInfoPropertyName = "PendingTransferInfo")]
[JsonSerializable(typeof(List<ScheduledJob>), TypeInfoPropertyName = "ListScheduledJob")]
[JsonSerializable(typeof(AppSettings), TypeInfoPropertyName = "AppSettingsInfo")]
[JsonSerializable(typeof(List<HistoryEntry>), TypeInfoPropertyName = "ListHistoryEntry")]
[JsonSerializable(typeof(BackupManifest), TypeInfoPropertyName = "BackupManifestInfo")]
[JsonSerializable(typeof(OrgJournal), TypeInfoPropertyName = "OrgJournalInfo")]
[JsonSerializable(typeof(List<AutoFolder>), TypeInfoPropertyName = "ListAutoFolder")]
internal sealed partial class AppJson : JsonSerializerContext { }

// the files a person may open (manifests inside a package, the backup manifest): indented, as they were before
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DesktopPersonalization.Snapshot), TypeInfoPropertyName = "DesktopSnapshot")]
[JsonSerializable(typeof(BluetoothMigration.Manifest), TypeInfoPropertyName = "BluetoothManifest")]
[JsonSerializable(typeof(DesktopLook.Manifest), TypeInfoPropertyName = "LookManifest")]
[JsonSerializable(typeof(BackupManifest), TypeInfoPropertyName = "BackupManifestInfo")]
internal sealed partial class AppJsonIndented : JsonSerializerContext { }

// the update source of a self-hosted feed may use any letter case for the property names
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(UpdateInfo), TypeInfoPropertyName = "UpdateInfoRecord")]
internal sealed partial class AppJsonCaseInsensitive : JsonSerializerContext { }
