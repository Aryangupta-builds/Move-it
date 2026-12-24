namespace MoveIt;

// Phase 7: the rules of "Disks and drives" (shrink a drive, make a new drive from a size the person chose). Pure logic: no Windows calls, so the self-check can run it anywhere.
// The numbers follow the migration placement (PlacementEngine.ProposeNewDrive): the same reserves, the same whole-GB rounding, the same refusals
// (not NTFS, BitLocker on or unknown, recovery / system partition, offline or read-only disk). A drive is never offered when its state is unknown.
public sealed record ShrinkProposal(int Disk, string Letter, long Bytes, long KeepFree);

/// Eligible = false with Problem == null means "not a drive to show" (USB, DVD, network); Problem != null is shown to the person as the reason.
public sealed record ShrinkRoom(bool Eligible, string? Problem, long Max, long Reserve);

public static class DiskPlanner
{
    const long GiB = 1L << 30;
    const long MiB = 1L << 20;

    /// How much of this drive can be given away. A shrink only takes free space (nothing on the drive is deleted or formatted) and the drive keeps room:
    /// the Windows drive max(20 GB, 15 %), others max(2 GB, 5 %). Windows' own smallest size limits it too; when that is unknown, a cautious 90 % of what is free.
    /// newPartition: the space is for a new drive, so an MBR disk that already holds 4 partitions cannot take it.
    public static ShrinkRoom RoomFor(VolumeInfo v, DiskLayout lay, bool newPartition)
    {
        string tag = v.Letter + ":";
        if (v.Type != DriveType.Fixed) return new(false, null, 0, 0);
        var why = PlacementEngine.WhyNotTarget(v);
        if (why != null) return new(false, why, 0, 0);
        if (v.Disk < 0) return new(false, $"{tag} could not be matched to one physical disk, so Move It does not change it.", 0, 0);
        var dk = lay.Disks.FirstOrDefault(x => x.Number == v.Disk);
        if (dk == null) return new(false, $"{tag}: Windows did not describe its disk, so Move It does not change it.", 0, 0);
        if (dk.Offline || dk.ReadOnly) return new(false, $"Disk {dk.Number} (with {tag}) is offline or read-only.", 0, 0);
        if (!string.Equals(v.Fs, "NTFS", StringComparison.OrdinalIgnoreCase)) return new(false, $"{tag} is {v.Fs}: only NTFS drives can be made smaller.", 0, 0);
        if (v.Bl != BitLockerState.Off) return new(false, $"{tag} may be encrypted with BitLocker. Move It does not resize encrypted drives (turn BitLocker off yourself first).", 0, 0);
        if (newPartition && string.Equals(v.DiskStyle, "MBR", StringComparison.OrdinalIgnoreCase) && v.DiskParts >= 4) return new(false, $"Disk {v.Disk} (with {tag}) already has 4 partitions (the most an MBR disk allows).", 0, 0);
        long reserve = v.IsSystem ? Math.Max(20 * GiB, v.Total * 15 / 100) : Math.Max(2 * GiB, v.Total * 5 / 100);
        long byFree = v.Free - reserve;
        long byWindows = v.MinSize >= 0 ? v.Total - v.MinSize : (long)(byFree * 0.9);
        long can = PlacementEngine.RoundDown(Math.Min(byFree, byWindows), GiB);
        if (can < GiB) return new(false, $"{tag} has {AppInfo.Fmt(Math.Max(v.Free, 0))} free and keeps {AppInfo.Fmt(reserve)} of it, so there is less than 1 GB to give.", 0, reserve);
        return new(true, null, can, reserve);
    }

    /// Unallocated space of a disk that a new drive can use: whole GB, with 64 MB left for the partition table. 0 = none usable.
    public static long UnallocatedRoom(DiskInfo d)
    {
        if (d.Offline || d.ReadOnly) return 0;
        long room = PlacementEngine.RoundDown(d.LargestFree - 64 * MiB, GiB);
        return room >= GiB ? room : 0;
    }

    /// The person asked to make [letter] smaller by [gb] GB. Null proposal = the reason is in Why (plain words, shown as it is).
    public static (ShrinkProposal? Proposal, string? Why) ProposeShrink(DiskLayout lay, string letter, long gb)
    {
        if (!lay.Detailed) return (null, "Move It could not read the disk layout of this laptop, so it does not change a drive.");
        var v = lay.Vol(letter); if (v == null) return (null, "That drive was not found.");
        var room = RoomFor(v, lay, newPartition: false);
        if (!room.Eligible) return (null, room.Problem ?? $"{v.Letter}: cannot be made smaller.");
        if (gb < 1) return (null, "Choose at least 1 GB.");
        long bytes = gb * GiB;
        if (bytes > room.Max) return (null, $"{v.Letter}: can give at most {AppInfo.Fmt(room.Max)}.");
        return (new ShrinkProposal(v.Disk, v.Letter, bytes, room.Reserve), null);
    }

    /// The person asked for a new drive of [gb] GB, either from unallocated space of [disk] (shrinkLetter null) or by shrinking [shrinkLetter].
    public static (NewDriveProposal? Proposal, string? Why) ProposeNew(DiskLayout lay, int disk, string? shrinkLetter, long gb, string label)
    {
        if (!lay.Detailed) return (null, "Move It could not read the disk layout of this laptop, so it does not change a drive.");
        if (gb < 1) return (null, "Choose at least 1 GB.");
        long bytes = gb * GiB;
        var letter = PlacementEngine.PickLetter(lay.UsedLetters);
        if (letter == null) return (null, "Every drive letter from D to Z is taken on this laptop.");
        string name = PlacementEngine.DriveLabel(label);
        if (shrinkLetter == null)
        {
            var d = lay.Disks.FirstOrDefault(x => x.Number == disk); if (d == null) return (null, "That disk was not found.");
            if (d.Offline || d.ReadOnly) return (null, $"Disk {d.Number} is offline or read-only.");
            if (string.Equals(d.Style, "MBR", StringComparison.OrdinalIgnoreCase) && d.Parts >= 4) return (null, $"Disk {d.Number} already has 4 partitions (the most an MBR disk allows).");
            long room = UnallocatedRoom(d);
            if (room == 0) return (null, $"Disk {d.Number} has no usable unallocated space.");
            if (bytes > room) return (null, $"Disk {d.Number} has {AppInfo.Fmt(room)} of unallocated space to use, not {AppInfo.Fmt(bytes)}.");
            return (new NewDriveProposal(d.Number, null, 0, bytes, bytes, letter.Value.ToString(), name, $"Unallocated space on disk {d.Number} ({d.Name}), {AppInfo.Fmt(d.LargestFree)} free", false), null);
        }
        var v = lay.Vol(shrinkLetter); if (v == null) return (null, "That drive was not found.");
        var r = RoomFor(v, lay, newPartition: true);
        if (!r.Eligible) return (null, r.Problem ?? $"{v.Letter}: cannot be made smaller.");
        if (bytes > r.Max) return (null, $"{v.Letter}: can give at most {AppInfo.Fmt(r.Max)}.");
        return (new NewDriveProposal(v.Disk, v.Letter, bytes, bytes, bytes, letter.Value.ToString(), name, $"Shrink {v.Letter}: ({AppInfo.Fmt(v.Free)} free of {AppInfo.Fmt(v.Total)}) by {AppInfo.Fmt(bytes)}, on disk {v.Disk}", false, r.Reserve), null);
    }

    // ---------- the words ----------

    public static string DiskTitle(DiskInfo d)
    {
        string kind = d.Kind ?? "", bus = d.Bus ?? "", style = d.Style ?? "", health = d.Health ?? "", dname = d.Name ?? "";
        var bits = new List<string> { AppInfo.Fmt(d.Size) };
        if (kind.Length > 0) bits.Add(kind);
        if (bus.Length > 0) bits.Add(bus);
        if (style.Length > 0) bits.Add(style);
        if (d.IsSystem) bits.Add("Windows disk");
        if (d.Offline) bits.Add("offline");
        if (d.ReadOnly) bits.Add("read-only");
        if (health.Length > 0 && health != "Healthy") bits.Add(health.ToLowerInvariant());
        return $"Disk {d.Number}: {(dname.Length > 0 ? dname : "unnamed disk")}  -  " + string.Join(", ", bits);
    }

    public static string VolumeLine(VolumeInfo v)
    {
        string label = v.Label ?? "", fs = v.Fs ?? "", health = v.Health ?? "";
        string name = label.Length > 0 ? label : "No name";
        if (!v.Ready) return $"{v.Letter}:  {name}  -  not ready (no disk inside, or locked)";
        string s = $"{v.Letter}:  {name}  -  {(fs.Length > 0 ? fs : "unknown file system")}, {AppInfo.Fmt(v.Free)} free of {AppInfo.Fmt(v.Total)}";
        if (v.PartKind is "Recovery" or "System" or "Reserved") s += $", {v.PartKind.ToLowerInvariant()} partition";
        if (health.Length > 0) s += ", " + health.ToLowerInvariant();
        return s;
    }

    public static string PartLine(PartInfo q) => (q.Kind switch
    {
        "System" => "EFI system partition (needed to start Windows)",
        "Reserved" => "Microsoft reserved partition",
        "Recovery" => "Recovery partition (Windows repair)",
        "Basic" => "Data partition without a drive letter",
        _ => "Other partition"
    }) + $"  -  {AppInfo.Fmt(q.Size)}";

    /// what the person sees before saying yes (also the list the self-check reads)
    public static IReadOnlyList<string> ShrinkSteps(ShrinkProposal p) => new[]
    {
        $"Make drive {p.Letter}: smaller by {AppInfo.Fmt(p.Bytes)}. Only free space is taken: nothing on the drive is deleted or formatted.",
        $"The freed space becomes unallocated space on disk {p.Disk}. You can use it for a new drive, or give it back with Disk Management > Extend Volume.",
        "Windows checks the drive again first, with administrator permission, and stops without a change if it is not safe (BitLocker, files that cannot be moved, too little free space left)."
    };
}
