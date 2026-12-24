using System.Globalization;
using System.Runtime.ExceptionServices;

namespace MoveIt;

// Phase 7 (Store edition): the disk and volume list WITHOUT PowerShell and WITHOUT administrator permission.
// It asks the same Windows Storage Management provider that the PowerShell Storage cmdlets (Get-Disk, Get-Partition, Get-Volume) use,
// directly through the WMI scripting COM object (namespace root\Microsoft\Windows\Storage), the same late-bound style as DriverWuaNative.
// Everything here only READS. Nothing is changed, so no permission question is asked. If Windows does not answer, DiskLayout.Detailed stays false
// and the rest of Move It already offers no drive change then (fail closed).
// The direct (Setup) edition keeps its PowerShell reader in DiskProbe: this class is used by the Store edition only.
/// one partition of a disk, with or without a drive letter (Letter = "" when it has none)
public sealed record PartInfo(int Disk, int Number, string Kind, long Size, string Letter);

public static class DiskNative
{
    const long GiB = 1L << 30;

    /// one partition as the Storage provider reports it (letter, disk, kind, smallest size Windows allows, BitLocker number, health text)
    public sealed record RawPart(string Letter, int Disk, string Kind, long Min, int Bl, string Health);

    // ---------- pure helpers (checked by the self-check, no Windows needed) ----------

    /// MSFT_Disk.PartitionStyle: 1 MBR, 2 GPT, 0 not initialised
    public static string Style(int code) => code switch { 1 => "MBR", 2 => "GPT", 0 => "RAW", _ => "Unknown" };

    /// MSFT_Disk.BusType
    public static string Bus(int code) => code switch
    {
        17 => "NVMe", 11 => "SATA", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 12 => "SD card", 13 => "MMC", 9 => "iSCSI", 15 => "Virtual", _ => ""
    };

    /// MSFT_PhysicalDisk.MediaType
    public static string Media(int code) => code switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "" };

    /// MSFT_Volume / MSFT_Disk HealthStatus: 0 healthy, 1 warning, 2 unhealthy, anything else = Windows does not say
    public static string Health(int code) => code switch { 0 => "Healthy", 1 => "Needs attention", 2 => "Not healthy", _ => "" };

    /// The kind of a partition, in the words the rest of Move It already uses (Recovery / System / Reserved are never written to or shrunk).
    /// A GPT type id wins over the MBR byte. An id Move It does not know is "Unknown", never guessed as a data partition.
    public static string PartKind(string? gptType, int mbrType)
    {
        string g = (gptType ?? "").Trim().Trim('{', '}').ToLowerInvariant();
        if (g.Length > 0)
            return g switch
            {
                "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7" => "Basic",
                "c12a7328-f81f-11d2-ba4b-00a0c93ec93b" => "System",
                "e3c9e316-0b5c-4db8-817d-f92df00215ae" => "Reserved",
                "de94bba4-06d1-4d40-a16a-bfd50179d6ac" => "Recovery",
                _ => "Unknown"
            };
        return mbrType switch { 0x27 => "Recovery", 0xEF => "System", _ => "Basic" };
    }

    /// WMI returns a char16 drive letter as a number (67 = 'C') or as text; 0 / empty = no letter
    public static string LetterOf(object? raw)
    {
        if (raw == null || raw is DBNull) return "";
        if (raw is string s) return s.Length == 1 && char.IsAsciiLetter(s[0]) ? char.ToUpperInvariant(s[0]).ToString() : "";
        try
        {
            long n = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            return n is >= 'A' and <= 'Z' or >= 'a' and <= 'z' ? char.ToUpperInvariant((char)n).ToString() : "";
        }
        catch { return ""; }
    }

    /// WMI returns a uint64 as text; a missing value is 0
    public static long Num(object? raw)
    {
        if (raw == null || raw is DBNull) return 0;
        return long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Max(0, v) : 0;
    }

    /// Joins what was read onto the basic drive list (same meaning as the PowerShell reader: unknown BitLocker stays Unknown, a locked drive is Locked).
    public static void Apply(DiskLayout lay, IReadOnlyList<DiskInfo> disks, IReadOnlyList<RawPart> parts, IReadOnlyList<PartInfo>? all = null)
    {
        foreach (var d in disks) lay.Disks.Add(d);
        if (all != null) lay.Partitions.AddRange(all);
        foreach (var x in parts)
        {
            string l = (x.Letter ?? "").ToUpperInvariant(); if (l.Length != 1) continue;
            int i = lay.Volumes.FindIndex(v => v.Letter == l); if (i < 0) continue;
            var old = lay.Volumes[i]; var dk = lay.Disks.FirstOrDefault(q => q.Number == x.Disk);
            var st = x.Bl == 0 ? BitLockerState.Off : x.Bl < 0 ? BitLockerState.Unknown : BitLockerState.On;
            if (!old.Ready && st != BitLockerState.Off) st = BitLockerState.Locked;
            lay.Volumes[i] = old with { Disk = x.Disk, PartKind = x.Kind, MinSize = x.Min, Bl = st, DiskStyle = dk?.Style ?? "", DiskParts = dk?.Parts ?? 0, Health = x.Health };
        }
        lay.Detailed = lay.Disks.Count > 0;
        if (!lay.Detailed) lay.Note = "Windows did not list any disk.";
    }

    // ---------- reading (Windows only) ----------

    /// Reads on its own STA thread (the shell object used for BitLocker needs one) and gives up after 45 s, like the PowerShell reader.
    /// Nothing is written to [lay] unless the read finished in time.
    public static void Enrich(DiskLayout lay)
    {
        (List<DiskInfo> Disks, List<RawPart> Parts, List<PartInfo> All)? built = null; ExceptionDispatchInfo? failed = null;
        var th = new Thread(() => { try { built = ReadAll(lay); } catch (Exception ex) { failed = ExceptionDispatchInfo.Capture(ex); } })
        { IsBackground = true, Name = "MoveIt-disk-read" };
        th.SetApartmentState(ApartmentState.STA); th.Start();
        if (!th.Join(45000)) throw new TimeoutException("Windows took too long to answer");
        failed?.Throw();
        if (built is { } b) Apply(lay, b.Disks, b.Parts, b.All);
    }

    static object? P(object o, string name) { try { dynamic d = o; return d.Properties_.Item(name).Value; } catch { return null; } }
    static string S(object? x) => x == null || x is DBNull ? "" : Convert.ToString(x, CultureInfo.InvariantCulture) ?? "";
    static int I(object? x) => (int)Math.Clamp(Num(x), int.MinValue, int.MaxValue);

    static (List<DiskInfo>, List<RawPart>, List<PartInfo>) ReadAll(DiskLayout lay)
    {
        var t = Type.GetTypeFromProgID("WbemScripting.SWbemLocator") ?? throw new InvalidOperationException("Windows storage information is not available on this PC.");
        dynamic locator = Activator.CreateInstance(t) ?? throw new InvalidOperationException("Windows storage information could not be started.");
        dynamic svc = locator.ConnectServer(".", @"root\Microsoft\Windows\Storage");

        // media type (SSD / HDD) comes from the physical disk list; it is a bonus, the disk list must work without it
        var media = new Dictionary<int, string>();
        try
        {
            foreach (object pd in (System.Collections.IEnumerable)svc.ExecQuery("SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk"))
                if (int.TryParse(S(P(pd, "DeviceId")), out int n)) media[n] = Media(I(P(pd, "MediaType")));
        }
        catch { }

        var disks = new List<DiskInfo>();
        foreach (object d in (System.Collections.IEnumerable)svc.ExecQuery("SELECT Number, FriendlyName, Size, LargestFreeExtent, PartitionStyle, IsSystem, IsOffline, IsReadOnly, NumberOfPartitions, BusType, HealthStatus FROM MSFT_Disk"))
        {
            int n = I(P(d, "Number"));
            disks.Add(new DiskInfo(n, S(P(d, "FriendlyName")).Trim(), Num(P(d, "Size")), Num(P(d, "LargestFreeExtent")), Style(I(P(d, "PartitionStyle"))), I(P(d, "NumberOfPartitions")),
                P(d, "IsSystem") is true, P(d, "IsOffline") is true, P(d, "IsReadOnly") is true,
                media.TryGetValue(n, out var m) ? m : "", Bus(I(P(d, "BusType"))), Health(I(P(d, "HealthStatus")))));
        }

        var health = new Dictionary<string, string>();
        try
        {
            foreach (object v in (System.Collections.IEnumerable)svc.ExecQuery("SELECT DriveLetter, HealthStatus FROM MSFT_Volume"))
            { var l = LetterOf(P(v, "DriveLetter")); if (l.Length == 1) health[l] = Health(I(P(v, "HealthStatus"))); }
        }
        catch { }

        object? shell = null; try { var st = Type.GetTypeFromProgID("Shell.Application"); if (st != null) shell = Activator.CreateInstance(st); } catch { }

        var parts = new List<RawPart>(); var all = new List<PartInfo>();
        foreach (object p in (System.Collections.IEnumerable)svc.ExecQuery("SELECT DiskNumber, PartitionNumber, Size, DriveLetter, GptType, MbrType FROM MSFT_Partition"))
        {
            string l = LetterOf(P(p, "DriveLetter"));
            string kind = PartKind(S(P(p, "GptType")), I(P(p, "MbrType")));
            all.Add(new PartInfo(I(P(p, "DiskNumber")), I(P(p, "PartitionNumber")), kind, Num(P(p, "Size")), l));
            if (l.Length != 1) continue;   // no drive letter: listed above, but nothing else is read for it
            var vol = lay.Vol(l);
            long min = -1;
            if (vol != null && vol.Ready && string.Equals(vol.Fs, "NTFS", StringComparison.OrdinalIgnoreCase))   // only a drive that can be shrunk needs its smallest size
            {
                try { dynamic pd = p; object r = pd.ExecMethod_("GetSupportedSize"); long v = Num(P(r, "SizeMin")); if (v > 0) min = v; } catch { }
            }
            int bl = -1;
            if (shell != null)
            {
                try { dynamic sh = shell; object? v = sh.NameSpace(l + ":").Self.ExtendedProperty("System.Volume.BitLockerProtection"); if (v != null && v is not DBNull) bl = Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { }
            }
            parts.Add(new RawPart(l, I(P(p, "DiskNumber")), kind, min, bl, health.TryGetValue(l, out var h) ? h : ""));
        }
        return (disks, parts, all);
    }
}
