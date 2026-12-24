using System.Text.Json;

namespace MoveIt;

// Self-check for the Phase 13 rules (MigrationPlacement.cs). Pure logic with made-up drives: no disk is read or changed.
public static partial class SelfTest
{
    const long G = 1L << 30;

    static VolumeInfo Vol(string l, long total, long free, bool sys = false, DriveType t = DriveType.Fixed, string kind = "Basic", BitLockerState bl = BitLockerState.Off, int disk = 0, long min = -1, string style = "GPT", int parts = 3, string fs = "NTFS", string label = "")
        => new(l, label, fs, total, free, t, true, sys, disk, kind, bl, min, style, parts);

    static string? PlacementCheck()
    {
        var env = new PlaceEnv("C", n => n switch { "Desktop" => @"C:\Users\u\Desktop", "Documents" => @"C:\Users\u\Documents", "Downloads" => @"C:\Users\u\Downloads", "Pictures" => @"C:\Users\u\Pictures", "Videos" => @"C:\Users\u\Videos", "Music" => @"C:\Users\u\Music", _ => null }, "");
        var offer = new MigrationOffer("OLD-PC", "Microsoft Windows NT 10.0.19045.0", "C",
            new[] { new SourceGroup("C", 40 * G, 100, 500 * G), new SourceGroup("D", 100 * G, 300, 1000 * G) },
            new Dictionary<string, long> { ["Documents"] = 30 * G, ["Pictures"] = 10 * G }, 1000);
        DiskLayout Lay(params VolumeInfo[] v) { var l = new DiskLayout { Detailed = true }; l.Volumes.AddRange(v); foreach (var x in v) l.UsedLetters.Add(x.Letter[0]); return l; }

        // a) same drives
        var lay1 = Lay(Vol("C", 500 * G, 300 * G, true), Vol("D", 1000 * G, 800 * G, disk: 1));
        var (a, pa) = PlacementEngine.PlanSameDrives(offer, lay1, env);
        if (a == null) return "same drives refused a normal case: " + string.Join("; ", pa);
        if (!a.TryMap("UserData/Documents/x/b.txt", out var r1, out var s1) || r1 != @"C:\Users\u\Documents" || s1 != "x/b.txt") return "the old C: user folders did not map to this user's Documents: " + r1 + " | " + s1;
        if (!a.TryMap("Drives/D/Games/x.bin", out var r2, out var s2) || r2 != @"D:\" || s2 != "Games/x.bin") return "old D: did not map to D: " + r2 + " | " + s2;
        if (!a.TryMap("Drives/D/Games/../../x.txt", out var r2b, out var s2b) || s2b.Contains("..")) return "a .. segment was not removed";
        if (a.TryMap("AppList/apps.json", out _, out _) || a.TryMap("DevSettings/VSCode/settings.json", out _, out _)) return "app list / settings must stay in the save folder";
        if (a.TryMap("Drives/E/x/y.txt", out _, out _)) return "a drive that was not offered was mapped";
        var (a2, pa2) = PlacementEngine.PlanSameDrives(offer, Lay(Vol("C", 500 * G, 300 * G, true)), env);
        if (a2 != null || pa2.Count == 0) return "same drives must be refused when this laptop has no D:";
        foreach (var (bad, why) in new[] { (Vol("D", 1000 * G, 800 * G, t: DriveType.CDRom), "DVD"), (Vol("D", 1000 * G, 800 * G, t: DriveType.Removable), "USB"), (Vol("D", 50 * G, 40 * G, kind: "Recovery"), "recovery"), (Vol("D", 1000 * G, 800 * G, bl: BitLockerState.Locked), "locked"), (Vol("D", 1000 * G, 800 * G, fs: "FAT32"), "FAT32"), (Vol("D", 1000 * G, 800 * G, label: "RECOVERY"), "label") })
            if (PlacementEngine.PlanSameDrives(offer, Lay(Vol("C", 500 * G, 300 * G, true), bad), env).Plan != null) return "same drives wrote to a " + why + " drive";
        if (PlacementEngine.PlanSameDrives(offer, Lay(Vol("C", 500 * G, 300 * G, true), Vol("D", 1000 * G, 90 * G)), env).Plan != null) return "same drives ignored a too small D:";
        if (PlacementEngine.PlanSameDrives(offer, Lay(Vol("C", 500 * G, 45 * G, true), Vol("D", 1000 * G, 800 * G)), env).Plan != null) return "the Windows drive was filled to the brim (it must keep max(10 GB, 5 %))";

        // c) a folder
        var (c, pc) = PlacementEngine.PlanFolder(offer, @"D:\Backup", lay1);
        if (c == null) return "a folder on D: was refused: " + string.Join("; ", pc);
        if (!c.TryMap("UserData/Documents/a.txt", out var r3, out var s3) || r3 != @"D:\Backup\OLD-PC\C" || s3 != "Documents/a.txt") return "folder layout is wrong: " + r3 + " | " + s3;
        if (!c.TryMap("Drives/D/Games/x.bin", out var r4, out var s4) || r4 != @"D:\Backup\OLD-PC\D" || s4 != "Games/x.bin") return "folder layout for D is wrong: " + r4 + " | " + s4;
        if (PlacementEngine.PlanFolder(offer, @"C:\Windows\System32", lay1).Plan != null) return "a folder inside Windows was accepted";
        if (PlacementEngine.PlanFolder(offer, @"\\server\share\x", lay1).Plan != null) return "a network folder was accepted";
        if (PlacementEngine.PlanFolder(offer, @"D:\x", Lay(Vol("C", 500 * G, 300 * G, true), Vol("D", 1000 * G, 20 * G))).Plan != null) return "a folder on a drive without room was accepted";

        // b) one new drive: from unallocated space, from a shrink, scaled to the disk; never BitLocker, never a full MBR disk
        var layU = Lay(Vol("C", 500 * G, 300 * G, true, bl: BitLockerState.On, min: 200 * G));
        layU.Disks.Add(new DiskInfo(0, "Disk0", 500 * G, 0, "GPT", 3, true, false, false)); layU.Disks.Add(new DiskInfo(1, "Disk1", 1000 * G, 600 * G, "GPT", 0, false, false, false));
        var (pu, _) = PlacementEngine.ProposeNewDrive(offer, layU);
        if (pu.Count != 1 || pu[0].Disk != 1 || pu[0].ShrinkLetter != null) return "unallocated space on the second disk was not the only offer";
        if (pu[0].Letter != "D" || pu[0].Label != "OLD-PC") return "new drive letter / label wrong: " + pu[0].Letter + " " + pu[0].Label;
        var one = new MigrationOffer("OLD-PC", "", "C", new[] { new SourceGroup("D", 100 * G, 10, 0) }, new Dictionary<string, long>(), 0);
        DiskLayout ShrinkLay(long free, string style = "GPT", int parts = 3, BitLockerState bl = BitLockerState.Off) { var l = Lay(Vol("C", 1000 * G, free, true, bl: bl, min: 300 * G, style: style, parts: parts)); l.Disks.Add(new DiskInfo(0, "Disk0", 1000 * G, 0, "GPT", parts, true, false, false)); return l; }
        var (ps, _) = PlacementEngine.ProposeNewDrive(one, ShrinkLay(600 * G));
        if (ps.Count != 1 || ps[0].ShrinkLetter != "C" || ps[0].NewSize != ps[0].IdealSize || ps[0].Smaller) return "a roomy drive did not give the ideal size";
        if (ps[0].NewSize < 100 * G || ps[0].NewSize > 130 * G) return "the new drive is not scaled to the data: " + ps[0].NewSize / G + " GB for 100 GB";
        var (pt, _) = PlacementEngine.ProposeNewDrive(one, ShrinkLay(270 * G));
        if (pt.Count != 1 || !pt[0].Smaller || pt[0].NewSize >= pt[0].IdealSize) return "a tight drive must give a smaller, scaled size";
        if (pt[0].ShrinkBytes > 270 * G - Math.Max(20 * G, 150 * G)) return "the shrink took the room Windows needs";
        var (pn, prn) = PlacementEngine.ProposeNewDrive(one, ShrinkLay(200 * G));
        if (pn.Count != 0 || prn.Count == 0) return "too little free space must give no new drive and say why";
        if (PlacementEngine.ProposeNewDrive(one, ShrinkLay(600 * G, bl: BitLockerState.On)).Options.Count != 0) return "a BitLocker drive was offered for a shrink";
        if (PlacementEngine.ProposeNewDrive(one, ShrinkLay(600 * G, bl: BitLockerState.Unknown)).Options.Count != 0) return "a drive with unknown BitLocker state was offered for a shrink (the script decides, the screen stays careful)";
        if (PlacementEngine.ProposeNewDrive(one, ShrinkLay(600 * G, style: "MBR", parts: 4)).Options.Count != 0) return "a full MBR disk was offered";
        var undetailed = Lay(Vol("C", 1000 * G, 600 * G, true)); undetailed.Detailed = false;
        if (PlacementEngine.ProposeNewDrive(one, undetailed).Options.Count != 0) return "a new drive was offered without a disk layout";

        // letters, labels
        if (PlacementEngine.PickLetter(new[] { 'A', 'B', 'C', 'D', 'e' }) != 'F') return "the next free letter is F";
        if (PlacementEngine.PickLetter("ABCDEFGHIJKLMNOPQRSTUVWXYZ") != null) return "no letter free must give null";
        foreach (var n in new[] { "MY LAPTOP's #1 / ünï", "", "'; Remove-Partition", new string('x', 60) })
            if (!System.Text.RegularExpressions.Regex.IsMatch(PlacementEngine.DriveLabel(n), @"^[A-Za-z0-9 _\-]{1,32}$")) return "a drive label is not safe for the script: " + PlacementEngine.DriveLabel(n);

        // the header field travels intact
        var wire = PlacementWire.Make("OLD-PC", new[] { ("UserData/Documents/a.txt", 10L), ("Drives/D/x/y.bin", 20L), ("Drives/E/z.txt", 7L), ("AppList/apps.json", 5L) });
        if (wire == null) return "no header field for a migration";
        using var doc = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(wire));
        var parsed = PlacementWire.Parse(doc.RootElement);
        if (parsed == null || parsed.Groups.Count != 3 || parsed.MetaBytes != 5 || parsed.UserFolders["Documents"] != 10 || parsed.DataBytes != 37) return "the migration header field was read wrongly";
        if (PlacementWire.Make("x", new[] { ("AppList/apps.json", 5L) }) != null) return "a transfer without placeable data must not send the field";

        // the elevated script: only checked values get in, and it never deletes or wipes anything
        var good = new NewDriveProposal(1, "C", 100 * G, 100 * G, 100 * G, "E", "OLD-PC", "x", false, 20 * G);
        const string pipe = "moveit-disk-0123456789abcdef0123456789abcdef";
        var script = PartitionRunner.BuildScript(good, pipe, true, @"C:\app\Assets\logo.ico", "S-1-5-21-1-2-3-1001", 20 * G);
        if (script.Contains("Set-Content") || script.Contains("$out=") || !script.Contains("NamedPipeClientStream")) return "the disk script does not answer through the pipe";
        foreach (var banned in new[] { "Remove-Partition", "Clear-Disk", "Initialize-Disk", "diskpart", "-Force:$true", "Format-Volume -Partition" }) if (script.Contains(banned)) return "the disk script contains " + banned;
        if (System.Text.RegularExpressions.Regex.Matches(script, "Format-Volume").Count != 1) return "the disk script must format exactly one thing: the new partition";
        if (!script.Contains("Safety stop: the new partition is not new") || !script.Contains("BitLocker")) return "the disk script lost a safety check";
        foreach (var bad in new[] { good with { Label = "A'B" }, good with { Letter = "C" }, good with { ShrinkLetter = "C:" }, good with { NewSize = 1000 } })
        { try { PartitionRunner.BuildScript(bad, pipe, false, "i", "", 0); return "a bad value reached the disk script: " + bad; } catch (ArgumentException) { } }
        try { PartitionRunner.BuildScript(good, @"C:\t\r.json", false, "i", "", 0); return "a file path was accepted as the answer channel"; } catch (ArgumentException) { }
        try { PartitionRunner.BuildScript(good, pipe, false, "i", "S-1-5; calc", 0); return "a bad SID reached the disk script"; } catch (ArgumentException) { }
        return null;
    }
}
