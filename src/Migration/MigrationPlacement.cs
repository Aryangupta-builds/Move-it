using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

// PHASE 13: where does the data of the OLD laptop go on the NEW laptop?
// The question is asked on the NEW laptop (it knows its own disks), BEFORE any data is sent, in Automatic and in Custom mode alike
// (the old laptop announces a full migration with the optional header field "mig"; an old Move It does not send it and nothing changes for it).
//
//   a) Same drives     old D: -> this laptop's D: (root). The old Windows drive (C:) never goes over Windows: its user folders go to THIS user's Desktop,
//                      Documents, Downloads, Pictures, Videos and Music.
//   b) One new drive   a NEW partition, named after the old laptop, holding everything. It is made ONLY from unallocated space or by SHRINKING free space
//                      of a drive, after a preview, a backup warning and an explicit confirmation. No existing partition is formatted or deleted.
//   c) A folder        <chosen folder>\<old laptop name>\...
//
// This file is plain logic plus the disk probe and the one elevated script. The screens are in PlacementUi.cs. Nothing here touches the OLD laptop.

public enum PlaceMode { SameDrives, NewDrive, Folder }
public enum BitLockerState { Off, On, Locked, Unknown }

// ---------- what the old laptop announces (header field "mig") ----------
public sealed record SourceGroup(string Letter, long Bytes, int Files, long DriveTotal);

public sealed record MigrationOffer(string FromName, string FromOs, string SysLetter, IReadOnlyList<SourceGroup> Groups, IReadOnlyDictionary<string, long> UserFolders, long MetaBytes)
{
    public long DataBytes => Groups.Sum(g => g.Bytes);
    public int DataFiles => Groups.Sum(g => g.Files);
    public bool IsUserGroup(SourceGroup g) => string.Equals(g.Letter, SysLetter, StringComparison.OrdinalIgnoreCase);
}

public static class PlacementWire
{
    static string[] Segs(string rel) => rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    // null = this file stays in the normal save folder (app list, bookmarks, editor settings, desktop look ...)
    public static string? GroupOf(string rel, string sysLetter)
    {
        var s = Segs(rel);
        if (s.Length >= 3 && s[0].Equals("UserData", StringComparison.OrdinalIgnoreCase)) return sysLetter;
        if (s.Length >= 3 && s[0].Equals("Drives", StringComparison.OrdinalIgnoreCase) && s[1].Length == 1 && char.IsAsciiLetter(s[1][0])) return s[1].ToUpperInvariant();
        return null;
    }

    // Sender: the header field. null = no data that can be placed (then no field is sent and the receiver works as before).
    public static Dictionary<string, object>? Make(string deviceName, IEnumerable<(string rel, long len)> files)
    {
        string sys = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\").Substring(0, 1).ToUpperInvariant();
        var bytes = new Dictionary<string, long>(); var count = new Dictionary<string, int>(); var user = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase); long meta = 0;
        foreach (var (rel, len) in files)
        {
            var g = GroupOf(rel, sys);
            if (g == null) { meta += len; continue; }
            bytes[g] = bytes.GetValueOrDefault(g) + len; count[g] = count.GetValueOrDefault(g) + 1;
            if (g == sys) { var n = Segs(rel)[1]; user[n] = user.GetValueOrDefault(n) + len; }
        }
        if (bytes.Count == 0) return null;
        var groups = new List<object>();
        foreach (var g in bytes.Keys.OrderBy(x => x))
        {
            long total = 0; try { total = new DriveInfo(g + ":\\").TotalSize; } catch { }
            groups.Add(new Dictionary<string, object> { ["l"] = g, ["b"] = bytes[g], ["f"] = count[g], ["t"] = total });
        }
        return new Dictionary<string, object>
        {
            ["n"] = deviceName, ["os"] = Environment.OSVersion.VersionString, ["sys"] = sys, ["g"] = groups,
            ["u"] = user.ToDictionary(k => k.Key, k => (object)k.Value), ["m"] = meta
        };
    }

    // Receiver: reads the field. Everything is length-limited and checked, because it comes from the other laptop.
    public static MigrationOffer? Parse(JsonElement e)
    {
        try
        {
            string S(string n, int max)
            {
                if (!e.TryGetProperty(n, out var v) || v.ValueKind != JsonValueKind.String) return "";
                var t = v.GetString() ?? "";
                return t.Length > max ? t.Substring(0, max) : t;
            }
            string sys = S("sys", 1).ToUpperInvariant(); if (sys.Length != 1 || sys[0] < 'A' || sys[0] > 'Z') sys = "C";
            var groups = new List<SourceGroup>();
            if (e.TryGetProperty("g", out var g) && g.ValueKind == JsonValueKind.Array)
                foreach (var x in g.EnumerateArray().Take(26))
                {
                    string l = x.TryGetProperty("l", out var lv) && lv.ValueKind == JsonValueKind.String ? (lv.GetString() ?? "").ToUpperInvariant() : "";
                    if (l.Length != 1 || l[0] < 'A' || l[0] > 'Z') continue;
                    long b = x.TryGetProperty("b", out var bv) && bv.ValueKind == JsonValueKind.Number ? Math.Max(0, bv.GetInt64()) : 0;
                    int f = x.TryGetProperty("f", out var fv) && fv.ValueKind == JsonValueKind.Number ? Math.Max(0, fv.GetInt32()) : 0;
                    long t = x.TryGetProperty("t", out var tv) && tv.ValueKind == JsonValueKind.Number ? Math.Max(0, tv.GetInt64()) : 0;
                    groups.Add(new SourceGroup(l, b, f, t));
                }
            var user = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (e.TryGetProperty("u", out var u) && u.ValueKind == JsonValueKind.Object)
                foreach (var p in u.EnumerateObject().Take(32)) if (p.Value.ValueKind == JsonValueKind.Number) user[Net.CleanSegment(p.Name)] = Math.Max(0, p.Value.GetInt64());
            long meta = e.TryGetProperty("m", out var mv) && mv.ValueKind == JsonValueKind.Number ? Math.Max(0, mv.GetInt64()) : 0;
            if (groups.Count == 0) return null;
            string name = S("n", 60).Trim(); if (name.Length == 0) name = "Old laptop";
            return new MigrationOffer(name, S("os", 80), sys, groups, user, meta);
        }
        catch { return null; }
    }
}

// ---------- this laptop's drives and disks ----------
public sealed record VolumeInfo(string Letter, string Label, string Fs, long Total, long Free, DriveType Type, bool Ready, bool IsSystem, int Disk, string PartKind, BitLockerState Bl, long MinSize, string DiskStyle, int DiskParts)
{
    public string Root => Letter + ":\\";
}

public sealed record DiskInfo(int Number, string Name, long Size, long LargestFree, string Style, int Parts, bool IsSystem, bool Offline, bool ReadOnly);

public sealed class DiskLayout
{
    public List<VolumeInfo> Volumes { get; } = new();
    public List<DiskInfo> Disks { get; } = new();
    public HashSet<char> UsedLetters { get; } = new();
    public bool Detailed;          // false = only the basic drive list was available (the disk tool did not answer): no new drive can be offered
    public string Note = "";
    public VolumeInfo? Vol(string letter) => Volumes.FirstOrDefault(v => string.Equals(v.Letter, letter, StringComparison.OrdinalIgnoreCase));
    public VolumeInfo? VolOfPath(string path)
    {
        try { var r = Path.GetPathRoot(Path.GetFullPath(path)); return string.IsNullOrEmpty(r) || r.StartsWith("\\\\") ? null : Vol(r.Substring(0, 1)); } catch { return null; }
    }
}

// where this user's folders and drives are (a parameter, so the rules can be tested without a real Windows)
public sealed record PlaceEnv(string SysLetter, Func<string, string?> KnownFolder, string OwnerSid)
{
    public static PlaceEnv Current()
    {
        string sys = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\").Substring(0, 1).ToUpperInvariant();
        string prof = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? Known(string n) => n.ToLowerInvariant() switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => Path.Combine(prof, "Downloads"),
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            _ => null
        };
        string sid = ""; try { sid = WindowsIdentity.GetCurrent().User?.Value ?? ""; } catch { }
        return new PlaceEnv(sys, Known, sid);
    }
}

public static class DiskProbe
{
    // The basic drive list always works. The disk tool (PowerShell Storage module, read only, no administrator rights) adds disk numbers, partition kinds,
    // the smallest size Windows allows and the BitLocker state. If it does not answer, Detailed stays false and Move It offers no new drive.
    public static DiskLayout Read()
    {
        var lay = new DiskLayout();
        lay.UsedLetters.Add('A'); lay.UsedLetters.Add('B');
        string sys = PlaceEnv.Current().SysLetter;
        foreach (var d in DriveInfo.GetDrives())
        {
            char c = char.ToUpperInvariant(d.Name[0]); lay.UsedLetters.Add(c);
            string label = "", fs = ""; long total = 0, free = 0; bool ready = false;
            try { ready = d.IsReady; if (ready) { label = d.VolumeLabel; fs = d.DriveFormat; total = d.TotalSize; free = d.AvailableFreeSpace; } } catch { ready = false; }
            lay.Volumes.Add(new VolumeInfo(c.ToString(), label, fs, total, free, d.DriveType, ready, c.ToString() == sys, -1, "Basic", BitLockerState.Unknown, -1, "", 0));
        }
        try   // mapped network drives that are not connected right now still keep their letter
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Network");
            if (k != null) foreach (var n in k.GetSubKeyNames()) if (n.Length == 1 && char.IsLetter(n[0])) lay.UsedLetters.Add(char.ToUpperInvariant(n[0]));
        }
        catch { }
        try { Enrich(lay); } catch (Exception ex) { lay.Note = "Disk details could not be read: " + ex.Message; }
        return lay;
    }

    const string Script = @"
$ErrorActionPreference='SilentlyContinue'
$disks=@(Get-Disk | ForEach-Object { [pscustomobject]@{ Number=[int]$_.Number; Name=[string]$_.FriendlyName; Size=[int64]$_.Size; Free=[int64]$_.LargestFreeExtent; Style=[string]$_.PartitionStyle; IsSystem=[bool]$_.IsSystem; Offline=[bool]$_.IsOffline; ReadOnly=[bool]$_.IsReadOnly; Parts=[int]$_.NumberOfPartitions } })
$parts=@(Get-Partition | Where-Object { $_.DriveLetter } | ForEach-Object {
  $l=[string]$_.DriveLetter; $min=-1; $bl=-1
  try { $s=Get-PartitionSupportedSize -DriveLetter $l -ErrorAction Stop; $min=[int64]$s.SizeMin } catch {}
  try { $v=(New-Object -ComObject Shell.Application).NameSpace($l+':').Self.ExtendedProperty('System.Volume.BitLockerProtection'); if($v -ne $null){ $bl=[int]$v } } catch {}
  [pscustomobject]@{ Letter=$l; Disk=[int]$_.DiskNumber; Type=[string]$_.Type; Min=$min; Bl=$bl }
})
[pscustomobject]@{ Disks=$disks; Parts=$parts } | ConvertTo-Json -Depth 4 -Compress";

    static IEnumerable<JsonElement> Arr(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : e.ValueKind == JsonValueKind.Object ? new[] { e } : Array.Empty<JsonElement>();

    static void Enrich(DiskLayout lay)
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        psi.ArgumentList.Add("-NoProfile"); psi.ArgumentList.Add("-NonInteractive"); psi.ArgumentList.Add("-ExecutionPolicy"); psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-EncodedCommand"); psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)));
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("PowerShell did not start");
        var outTask = p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(45000)) { try { p.Kill(true); } catch { } throw new TimeoutException("the disk tool took too long"); }
        string json = outTask.GetAwaiter().GetResult().Trim();
        if (json.Length == 0) throw new InvalidOperationException("the disk tool gave no answer");
        using var doc = JsonDocument.Parse(json); var root = doc.RootElement;
        if (root.TryGetProperty("Disks", out var disks))
            foreach (var d in Arr(disks))
                lay.Disks.Add(new DiskInfo(d.GetProperty("Number").GetInt32(), d.GetProperty("Name").GetString() ?? "", d.GetProperty("Size").GetInt64(), d.GetProperty("Free").GetInt64(),
                    d.GetProperty("Style").GetString() ?? "", d.GetProperty("Parts").GetInt32(), d.GetProperty("IsSystem").GetBoolean(), d.GetProperty("Offline").GetBoolean(), d.GetProperty("ReadOnly").GetBoolean()));
        if (root.TryGetProperty("Parts", out var parts))
            foreach (var x in Arr(parts))
            {
                string l = (x.GetProperty("Letter").GetString() ?? "").ToUpperInvariant(); if (l.Length != 1) continue;
                int i = lay.Volumes.FindIndex(v => v.Letter == l); if (i < 0) continue;
                var old = lay.Volumes[i]; int disk = x.GetProperty("Disk").GetInt32(); var dk = lay.Disks.FirstOrDefault(q => q.Number == disk);
                int bl = x.GetProperty("Bl").GetInt32();
                var st = bl == 0 ? BitLockerState.Off : bl < 0 ? BitLockerState.Unknown : BitLockerState.On;
                if (!old.Ready && st != BitLockerState.Off) st = BitLockerState.Locked;
                lay.Volumes[i] = old with { Disk = disk, PartKind = x.GetProperty("Type").GetString() ?? "Basic", MinSize = x.GetProperty("Min").GetInt64(), Bl = st, DiskStyle = dk?.Style ?? "", DiskParts = dk?.Parts ?? 0 };
            }
        lay.Detailed = lay.Disks.Count > 0;
        if (!lay.Detailed) lay.Note = "The disk tool did not list any disk.";
    }
}

// ---------- the plan: one answer to "where does it go" ----------
public sealed class PlacementPlan
{
    public PlaceMode Mode { get; init; }
    public string OldName { get; init; } = "";
    public string SysLetter { get; init; } = "C";
    public string? Base { get; init; }                                    // b / c: <base>\<letter>\...
    public Dictionary<string, string> DriveRoots { get; } = new();        // a: old letter -> "D:\"
    public Dictionary<string, string> KnownDirs { get; } = new(StringComparer.OrdinalIgnoreCase);   // a: "Documents" -> this user's Documents
    public Dictionary<string, long> NeedByVolume { get; } = new(StringComparer.OrdinalIgnoreCase);  // "D:\" -> bytes that will be written there
    public List<string> Lines { get; } = new();
    public string SenderIp { get; set; } = "";
    public long PlacedBytes { get; init; }
    public HashSet<string> Letters { get; init; } = new();

    public string? OpenFolder => Mode == PlaceMode.SameDrives ? (KnownDirs.TryGetValue("Documents", out var d) ? Path.GetDirectoryName(d) : null) : Base;

    // same sender again (a resumed send, the final check): the same place is used, nothing is asked twice
    public bool Matches(MigrationOffer o) => string.Equals(o.FromName, OldName, StringComparison.OrdinalIgnoreCase) && o.Groups.All(g => Letters.Contains(g.Letter));

    static string[] Segs(string rel) => rel.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "." && p != "..").ToArray();

    // true = this relative path of the old laptop goes to (root, subRel) instead of the normal save folder. Never leaves root: the caller cleans every segment and checks "inside".
    public bool TryMap(string rel, out string root, out string subRel)
    {
        root = ""; subRel = "";
        var s = Segs(rel); string? g = PlacementWire.GroupOf(string.Join('/', s), SysLetter);
        if (g == null) return false;
        bool user = g == SysLetter && s[0].Equals("UserData", StringComparison.OrdinalIgnoreCase);
        var rest = user ? s.Skip(1).ToArray() : s.Skip(2).ToArray();   // user: "Documents/a.txt"; drive: "folder/a.txt"
        if (rest.Length == 0) return false;
        if (Mode == PlaceMode.SameDrives)
        {
            if (user)
            {
                if (!KnownDirs.TryGetValue(rest[0], out var kd) || rest.Length < 2) return false;
                root = kd; subRel = string.Join('/', rest.Skip(1)); return true;
            }
            if (!DriveRoots.TryGetValue(g, out var dr)) return false;
            root = dr; subRel = string.Join('/', rest); return true;
        }
        if (Base == null) return false;
        root = Path.Combine(Base, g); subRel = string.Join('/', rest); return true;
    }

    // Free space now, on every drive that will be written (the old announced sizes + a safety margin; the Windows drive also keeps room for Windows).
    public bool SpaceOk(out string why)
    {
        why = "";
        foreach (var (vol, bytes) in NeedByVolume)
        {
            try
            {
                var d = new DriveInfo(vol); long free = d.AvailableFreeSpace;
                long keep = PlacementEngine.KeepFree(vol, d.TotalSize);
                if (free - keep < MigrationEstimate.SpaceNeeded(bytes)) { why = $"{vol.TrimEnd('\\')} has {AppInfo.Fmt(free)} free, the data needs {AppInfo.Fmt(MigrationEstimate.SpaceNeeded(bytes))}" + (keep > 0 ? $" and Windows keeps {AppInfo.Fmt(keep)}" : "") + "."; return false; }
            }
            catch { }   // unknown free space (network folder): the write itself will report a full disk
        }
        return true;
    }

    public string DoneText()
    {
        var l = new List<string> { "Where the data of " + OldName + " went:" };
        l.AddRange(Lines.Select(x => " - " + x));
        return string.Join("\n", l);
    }
}

public sealed record NewDriveProposal(int Disk, string? ShrinkLetter, long ShrinkBytes, long NewSize, long IdealSize, string Letter, string Label, string Where, bool Smaller, long KeepFree = 0);

public static class PlacementEngine
{
    const long GiB = 1L << 30;
    static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase) { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music" };

    public static long RoundUp(long v, long unit) => (v + unit - 1) / unit * unit;
    public static long RoundDown(long v, long unit) => v / unit * unit;

    // room that stays free on a drive after the migration. The Windows drive keeps room for Windows (updates, page file): the larger of 10 GB or 5 %.
    public static long KeepFree(string volRoot, long total)
    {
        string sys = (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\");
        return string.Equals(volRoot.TrimEnd('\\'), sys.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? Math.Max(10 * GiB, total / 20) : 0;
    }
    static long Keep(VolumeInfo v) => v.IsSystem ? Math.Max(10 * GiB, v.Total / 20) : 0;

    // first free letter from D upward (A, B and C are never used)
    public static char? PickLetter(IEnumerable<char> used)
    {
        var u = new HashSet<char>(used.Select(char.ToUpperInvariant));
        for (char c = 'D'; c <= 'Z'; c++) if (!u.Contains(c)) return c;
        return null;
    }

    // A volume label: letters, digits, space, - and _ only, at most 32 characters (the NTFS limit). Safe to put in a script.
    public static string DriveLabel(string oldName)
    {
        var sb = new StringBuilder();
        foreach (var ch in oldName.Trim()) sb.Append(char.IsAsciiLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_' ? ch : '-');
        var t = sb.ToString().Trim(' ', '-');
        if (t.Length > 32) t = t[..32].TrimEnd(' ', '-');
        return t.Length == 0 ? "MoveIt" : t;
    }

    public static string FolderName(string oldName) => Net.CleanSegment(oldName.Trim().Length == 0 ? "Old laptop" : oldName.Trim());

    // null = data may be written to this drive. Never a recovery / EFI partition, never a drive that is locked, not ready or not a fixed disk.
    public static string? WhyNotTarget(VolumeInfo v, bool fixedOnly = true)
    {
        if (fixedOnly && v.Type != DriveType.Fixed) return $"{v.Letter}: is a USB, DVD or network drive here, not a fixed disk.";
        if (v.Type is DriveType.CDRom or DriveType.NoRootDirectory or DriveType.Unknown) return $"{v.Letter}: is not a disk that can hold files.";
        if (v.Type == DriveType.Network) return $"{v.Letter}: is a network drive.";
        if (v.Bl == BitLockerState.Locked || !v.Ready) return $"{v.Letter}: is locked (BitLocker) or not ready.";
        if (v.PartKind is "Recovery" or "System" or "Reserved" || Regex.IsMatch(v.Label ?? "", "recover|restore|system reserved|^esp$|^efi", RegexOptions.IgnoreCase)) return $"{v.Letter}: is a recovery or system partition. Move It never writes there.";
        if (!Regex.IsMatch(v.Fs ?? "", "^(NTFS|ReFS|exFAT)$", RegexOptions.IgnoreCase)) return $"{v.Letter}: uses {(string.IsNullOrEmpty(v.Fs) ? "an unknown file system" : v.Fs)}, which cannot hold big files.";
        return null;
    }

    static void Need(PlacementPlan p, string root, long bytes) { p.NeedByVolume[root] = p.NeedByVolume.GetValueOrDefault(root) + bytes; }
    static string VolRoot(string path) { try { return (Path.GetPathRoot(Path.GetFullPath(path)) ?? "").ToUpperInvariant(); } catch { return ""; } }

    // ---- a) same drives ----
    public static (PlacementPlan? Plan, List<string> Problems) PlanSameDrives(MigrationOffer o, DiskLayout lay, PlaceEnv env)
    {
        var problems = new List<string>(); var lines = new List<string>();
        var plan = new PlacementPlan { Mode = PlaceMode.SameDrives, OldName = o.FromName, SysLetter = o.SysLetter, PlacedBytes = o.DataBytes, Letters = o.Groups.Select(g => g.Letter).ToHashSet() };
        foreach (var g in o.Groups)
        {
            if (o.IsUserGroup(g))
            {
                foreach (var (name, bytes) in o.UserFolders)
                {
                    string? dir = Known.Contains(name) ? env.KnownFolder(name) : null;
                    if (dir == null || dir.Length == 0) { problems.Add($"There is no place for the old folder \"{name}\" in this user's folders."); continue; }
                    plan.KnownDirs[name] = dir; Need(plan, VolRoot(dir), bytes);
                }
                lines.Add($"Old {g.Letter}: (user folders, {AppInfo.Fmt(g.Bytes)}) -> your Desktop, Documents, Downloads, Pictures, Videos and Music on this laptop. Windows itself is never touched.");
                continue;
            }
            var v = lay.Vol(g.Letter);
            if (v == null) { problems.Add($"The old laptop has a drive {g.Letter}: ({AppInfo.Fmt(g.Bytes)}), this laptop has no drive {g.Letter}:."); continue; }
            var why = WhyNotTarget(v);
            if (why != null) { problems.Add($"Old {g.Letter}: cannot go to {g.Letter}: here. {why}"); continue; }
            plan.DriveRoots[g.Letter] = v.Root; Need(plan, v.Root.ToUpperInvariant(), g.Bytes);
            lines.Add($"Old {g.Letter}: ({AppInfo.Fmt(g.Bytes)}) -> {g.Letter}: on this laptop ({AppInfo.Fmt(v.Free)} free).");
        }
        CheckSpace(plan, lay, problems);
        plan.Lines.AddRange(lines);
        return (problems.Count == 0 ? plan : null, problems);
    }

    static void CheckSpace(PlacementPlan plan, DiskLayout lay, List<string> problems)
    {
        foreach (var (vol, bytes) in plan.NeedByVolume)
        {
            var v = lay.Volumes.FirstOrDefault(x => string.Equals(x.Root, vol, StringComparison.OrdinalIgnoreCase)); if (v == null || !v.Ready) continue;
            long need = MigrationEstimate.SpaceNeeded(bytes), keep = Keep(v);
            if (v.Free - keep < need) problems.Add($"{v.Letter}: has {AppInfo.Fmt(v.Free)} free, the data needs {AppInfo.Fmt(need)}" + (keep > 0 ? $" and Windows keeps {AppInfo.Fmt(keep)} free." : "."));
        }
    }

    // ---- c) a folder (also the end of b: the new drive is the base) ----
    public static (PlacementPlan? Plan, List<string> Problems) PlanFolder(MigrationOffer o, string folder, DiskLayout lay, PlaceMode mode = PlaceMode.Folder)
    {
        var problems = new List<string>();
        string full;
        try { full = Path.GetFullPath(folder.Trim()); } catch { return (null, new() { "That is not a valid folder path." }); }
        if (full.StartsWith("\\\\")) return (null, new() { "Network folders are not supported: a migration needs a fast local or USB disk." });
        string? prot = mode == PlaceMode.Folder ? OsGuard.WhyProtected(full) : null;
        if (prot != null) return (null, new() { "This folder cannot be used: " + prot });
        var v = lay.VolOfPath(full);
        if (v == null) problems.Add("The drive of that folder is not known on this laptop.");
        else
        {
            var why = WhyNotTarget(v, fixedOnly: false); if (why != null) problems.Add(why);
            long need = MigrationEstimate.SpaceNeeded(o.DataBytes), keep = Keep(v);
            if (v.Ready && v.Free - keep < need) problems.Add($"{v.Letter}: has {AppInfo.Fmt(v.Free)} free, the data needs {AppInfo.Fmt(need)}" + (keep > 0 ? $" and Windows keeps {AppInfo.Fmt(keep)} free." : "."));
        }
        if (problems.Count > 0) return (null, problems);
        string baseDir = mode == PlaceMode.NewDrive ? full : Path.Combine(full, FolderName(o.FromName));
        var plan = new PlacementPlan { Mode = mode, OldName = o.FromName, SysLetter = o.SysLetter, Base = baseDir, PlacedBytes = o.DataBytes, Letters = o.Groups.Select(g => g.Letter).ToHashSet() };
        Need(plan, (v!.Root).ToUpperInvariant(), o.DataBytes);
        foreach (var g in o.Groups)
            plan.Lines.Add(o.IsUserGroup(g) ? $"Old {g.Letter}: user folders ({AppInfo.Fmt(g.Bytes)}) -> {Path.Combine(baseDir, g.Letter)}" : $"Old {g.Letter}: ({AppInfo.Fmt(g.Bytes)}) -> {Path.Combine(baseDir, g.Letter)}");
        return (plan, problems);
    }

    // ---- b) one new drive: what can be offered ----
    // The size is scaled to the data and to this disk: ideal = data + safety margin + 15 % room to grow (at least 2 GB), in whole GB.
    // A shrink never takes more than Windows allows, and the source drive keeps room: the Windows drive max(20 GB, 15 %), others max(2 GB, 5 %).
    public static (List<NewDriveProposal> Options, List<string> Problems) ProposeNewDrive(MigrationOffer o, DiskLayout lay)
    {
        var opts = new List<NewDriveProposal>(); var problems = new List<string>();
        if (!lay.Detailed) { problems.Add("Move It could not read the disk layout of this laptop" + (lay.Note.Length > 0 ? " (" + lay.Note + ")" : "") + ", so it does not offer a new drive."); return (opts, problems); }
        long need = RoundUp(MigrationEstimate.SpaceNeeded(o.DataBytes), GiB);
        long ideal = RoundUp(need + Math.Max(need * 15 / 100, 2 * GiB), GiB);
        var letter = PickLetter(lay.UsedLetters);
        if (letter == null) { problems.Add("Every drive letter from D to Z is taken on this laptop."); return (opts, problems); }
        string label = DriveLabel(o.FromName);
        // 1. unallocated space on a disk: nothing is shrunk
        foreach (var d in lay.Disks.OrderBy(x => x.IsSystem).ThenByDescending(x => x.LargestFree))
        {
            if (d.Offline || d.ReadOnly) continue;
            if (string.Equals(d.Style, "MBR", StringComparison.OrdinalIgnoreCase) && d.Parts >= 4) { problems.Add($"Disk {d.Number} already has 4 partitions (the most an MBR disk allows)."); continue; }
            long size = Math.Min(ideal, RoundDown(d.LargestFree - 64L * (1 << 20), GiB));
            if (size >= need) opts.Add(new NewDriveProposal(d.Number, null, 0, size, ideal, letter.Value.ToString(), label, $"Unallocated space on disk {d.Number} ({d.Name}), {AppInfo.Fmt(d.LargestFree)} free", size < ideal));
        }
        // 2. free space inside an existing drive: it is shrunk, never formatted or deleted
        foreach (var v in lay.Volumes.Where(x => x.Type == DriveType.Fixed).OrderBy(x => x.IsSystem).ThenByDescending(x => x.Free))
        {
            string tag = $"{v.Letter}:";
            if (v.Disk < 0) continue;
            var dk = lay.Disks.FirstOrDefault(x => x.Number == v.Disk); if (dk == null || dk.Offline || dk.ReadOnly) continue;
            if (WhyNotTarget(v) != null) continue;
            if (!string.Equals(v.Fs, "NTFS", StringComparison.OrdinalIgnoreCase)) { problems.Add($"{tag} is {v.Fs}: only NTFS drives can be made smaller."); continue; }
            if (v.Bl != BitLockerState.Off) { problems.Add($"{tag} may be encrypted with BitLocker. Move It does not resize encrypted drives (turn BitLocker off yourself, or use a folder)."); continue; }
            if (string.Equals(v.DiskStyle, "MBR", StringComparison.OrdinalIgnoreCase) && v.DiskParts >= 4) { problems.Add($"Disk {v.Disk} (with {tag}) already has 4 partitions (the most an MBR disk allows)."); continue; }
            long reserve = v.IsSystem ? Math.Max(20 * GiB, v.Total * 15 / 100) : Math.Max(2 * GiB, v.Total * 5 / 100);
            long byFree = v.Free - reserve;
            long byWindows = v.MinSize >= 0 ? v.Total - v.MinSize : (long)(byFree * 0.9);   // smallest size Windows allows; unknown = a cautious 90 % of what is free
            long can = RoundDown(Math.Min(byFree, byWindows), GiB);
            long size = Math.Min(ideal, can);
            if (size < need) { problems.Add($"{tag} can give {AppInfo.Fmt(Math.Max(can, 0))} (it keeps {AppInfo.Fmt(reserve)} free), the data needs {AppInfo.Fmt(need)}."); continue; }
            opts.Add(new NewDriveProposal(v.Disk, v.Letter, size, size, ideal, letter.Value.ToString(), label, $"Shrink {tag} ({AppInfo.Fmt(v.Free)} free of {AppInfo.Fmt(v.Total)}) by {AppInfo.Fmt(size)}, on disk {v.Disk}", size < ideal, reserve));
        }
        return (opts, problems);
    }
}

// ---------- the one elevated step: shrink free space (or use unallocated space) and make the new drive ----------
public sealed record PartResult(bool Ok, string Letter, string Message, bool Shrunk, bool RolledBack);

public static class PartitionRunner
{
    static readonly Regex SidRx = new(@"^S-1-[0-9\-]{5,80}$");

    // Everything that reaches the script is a number, one letter, a checked label or a SID: nothing from the other laptop and nothing free-form.
    public static string BuildScript(NewDriveProposal p, string outFile, bool brand, string icoPath, string ownerSid, long keepFreeAfter)
    {
        if (p.ShrinkLetter != null && !(p.ShrinkLetter.Length == 1 && p.ShrinkLetter[0] is >= 'A' and <= 'Z')) throw new ArgumentException("bad drive letter");
        if (!(p.Letter.Length == 1 && p.Letter[0] is >= 'D' and <= 'Z')) throw new ArgumentException("bad new drive letter");
        if (!Regex.IsMatch(p.Label, @"^[A-Za-z0-9 _\-]{1,32}$")) throw new ArgumentException("bad label");
        if (ownerSid.Length > 0 && !SidRx.IsMatch(ownerSid)) throw new ArgumentException("bad SID");
        if (p.Disk < 0 || p.NewSize < (1L << 30)) throw new ArgumentException("bad size");
        string q(string s) => s.Replace("'", "''");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("$out='" + q(outFile) + "'");
        sb.AppendLine("$disk=" + p.Disk + "; $src='" + (p.ShrinkLetter ?? "") + "'; $shrink=" + p.ShrinkBytes + "; $size=" + p.NewSize + "; $want='" + p.Letter + "'; $label='" + p.Label + "'; $sid='" + ownerSid + "'");
        sb.AppendLine("$brand=" + (brand ? "$true" : "$false") + "; $ico='" + q(icoPath) + "'; $keepAfter=" + keepFreeAfter);
        sb.AppendLine(@"
$step='check'; $shrunk=$false; $np=$null; $rolled=$false; $final=''
try {
  $d=Get-Disk -Number $disk
  if ($d.IsOffline -or $d.IsReadOnly) { throw 'The disk is offline or read-only.' }
  $before=@(Get-Partition -DiskNumber $disk | ForEach-Object { $_.PartitionNumber })
  if ($src -ne '') {
    $p=Get-Partition -DriveLetter $src
    if ($p.DiskNumber -ne $disk) { throw 'The drive is no longer on the disk that was shown to you. Nothing was changed.' }
    if ($p.Type -in 'Recovery','System','Reserved') { throw 'That is a recovery or system partition. Nothing was changed.' }
    $bl='Unknown'
    try { $b=Get-BitLockerVolume -MountPoint ($src+':') -ErrorAction Stop; if ($b.VolumeStatus -eq 'FullyDecrypted' -and $b.ProtectionStatus -eq 'Off') { $bl='Off' } else { $bl='On' } }
    catch { try { $t=(& manage-bde.exe -status ($src+':') 2>&1 | Out-String); if ($t -match 'Fully Decrypted') { $bl='Off' } elseif ($t -match 'Encrypt|Protection On|Locked') { $bl='On' } } catch {} }
    if ($bl -ne 'Off') { throw ('BitLocker is on, or its state could not be read, for ' + $src + ': Move It does not resize it. Nothing was changed.') }
    $sup=Get-PartitionSupportedSize -DriveLetter $src
    $newSz=[int64]$p.Size - $shrink
    if ($newSz -lt [int64]$sup.SizeMin) { throw 'Windows cannot make this drive that much smaller (files that cannot be moved are in the way). Nothing was changed.' }
    $v=Get-Volume -DriveLetter $src
    if (([int64]$v.SizeRemaining - $shrink) -lt $keepAfter) { throw 'Too little free space would be left on this drive. Nothing was changed.' }
    $step='shrink'
    Resize-Partition -DriveLetter $src -Size $newSz
    $shrunk=$true
  }
  $step='create'
  $free=[int64](Get-Disk -Number $disk).LargestFreeExtent
  $mb=[int64]1048576
  if ($free -lt $size) { $size=[int64]([math]::Floor(($free-64*$mb)/1GB)*1GB) }
  if ($size -lt 1GB) { throw 'There is not enough unallocated space for the new drive.' }
  $used=@(); $used+=@(Get-Volume | Where-Object { $_.DriveLetter } | ForEach-Object { [string]$_.DriveLetter }); $used+=@(Get-PSDrive -PSProvider FileSystem | ForEach-Object { $_.Name })
  $use=$null
  if ($used -notcontains $want) { $use=$want } else { foreach ($c in [char[]]'DEFGHIJKLMNOPQRSTUVWXYZ') { if ($used -notcontains [string]$c) { $use=[string]$c; break } } }
  if ($use) { $np=New-Partition -DiskNumber $disk -Size $size -DriveLetter $use } else { $np=New-Partition -DiskNumber $disk -Size $size -AssignDriveLetter }
  $pn=[int]$np.PartitionNumber
  if ($before -contains $pn) { throw 'Safety stop: the new partition is not new. Nothing was formatted.' }
  Start-Sleep -Seconds 2
  $nv=Get-Partition -DiskNumber $disk -PartitionNumber $pn | Get-Volume
  if ($nv -and $nv.FileSystem -and $nv.FileSystem -ne 'RAW') { throw 'Safety stop: the new partition already has a file system. Nothing was formatted.' }
  $step='format'
  $L=[string](Get-Partition -DiskNumber $disk -PartitionNumber $pn).DriveLetter
  Format-Volume -DriveLetter $L -FileSystem NTFS -NewFileSystemLabel $label -Confirm:$false | Out-Null
  $step='finish'
  $root=$L+':\'
  if ($sid -ne '') { & icacls.exe $root /grant ('*'+$sid+':(OI)(CI)M') | Out-Null }
  if ($brand -and (Test-Path -LiteralPath $ico)) {
    try {
      Copy-Item -LiteralPath $ico -Destination ($root+'.moveit-drive.ico') -Force
      [IO.File]::WriteAllText(($root+'autorun.inf'), ""[autorun]`r`nicon=.moveit-drive.ico`r`nlabel=$label`r`n"")
      (Get-Item -LiteralPath ($root+'.moveit-drive.ico') -Force).Attributes='Hidden,System'
      (Get-Item -LiteralPath ($root+'autorun.inf') -Force).Attributes='Hidden,System'
    } catch {}
  }
  $final=$L
  [pscustomobject]@{ Ok=$true; Letter=$L; Shrunk=$shrunk; Rolled=$false; Error='' } | ConvertTo-Json -Compress | Set-Content -Path $out -Encoding UTF8
} catch {
  $msg=[string]$_.Exception.Message
  if ($shrunk -and -not $np) { try { $s2=Get-PartitionSupportedSize -DriveLetter $src; Resize-Partition -DriveLetter $src -Size $s2.SizeMax; $rolled=$true } catch {} }
  [pscustomobject]@{ Ok=$false; Letter=''; Shrunk=$shrunk; Rolled=$rolled; Error=($msg + ' (step: ' + $step + ')') } | ConvertTo-Json -Compress | Set-Content -Path $out -Encoding UTF8
}");
        return sb.ToString();
    }

    public static async Task<PartResult> RunAsync(NewDriveProposal p, bool brand, CancellationToken ct)
    {
        if (StoreEdition.IsStore) return new(false, "", StoreEdition.Explain(StoreFeature.AdminActions) + " Nothing was changed.", false, false);
        string dir = Path.Combine(Path.GetTempPath(), "MoveIt-newdrive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string outFile = Path.Combine(dir, "result.json"), ps1 = Path.Combine(dir, "newdrive.ps1");
        try
        {
            string ico = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.ico");
            string sid = ""; try { sid = WindowsIdentity.GetCurrent().User?.Value ?? ""; } catch { }
            await File.WriteAllTextAsync(ps1, BuildScript(p, outFile, brand, ico, sid, p.KeepFree), new UTF8Encoding(true), ct);
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{ps1}\"" };
            Process? pr;
            try { pr = Process.Start(psi); }
            catch (System.ComponentModel.Win32Exception w) when (w.NativeErrorCode == 1223) { return new(false, "", "You did not allow Move It to make changes (the Windows question was cancelled). Nothing was changed.", false, false); }
            if (pr == null) return new(false, "", "The disk step could not be started. Nothing was changed.", false, false);
            using (pr) await pr.WaitForExitAsync(ct);   // not cancellable once it runs: a half-finished shrink must be able to finish or roll back
            if (!File.Exists(outFile)) return new(false, "", "Windows did not report a result. Open Disk Management to see what state the disk is in.", false, false);
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(outFile, CancellationToken.None)); var r = doc.RootElement;
            bool ok = r.GetProperty("Ok").GetBoolean(); bool shr = r.GetProperty("Shrunk").GetBoolean(), rolled = r.GetProperty("Rolled").GetBoolean();
            string err = r.TryGetProperty("Error", out var e) ? e.GetString() ?? "" : "", letter = r.TryGetProperty("Letter", out var l) ? l.GetString() ?? "" : "";
            if (ok) return new(true, letter, "", shr, false);
            if (shr && rolled) err += " The drive was made smaller and then made as big as before again.";
            else if (shr) err += $" The drive {p.ShrinkLetter}: was made smaller by {AppInfo.Fmt(p.ShrinkBytes)}; that space is unallocated. Use Disk Management > Extend Volume to take it back, or finish the new drive there.";
            return new(false, "", err, shr, rolled);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
