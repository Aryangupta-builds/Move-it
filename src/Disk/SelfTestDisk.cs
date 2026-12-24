namespace MoveIt;

// Self-check for Phase 7 (disks and drives): the reader's pure helpers, the shrink / new drive rules and the safety of the two elevated scripts.
// Pure logic, no Windows calls, no administrator: it runs on any PC (MoveIt.exe --selftest).
public static partial class SelfTest
{
    static string? DiskPhase7Check()
    {
        const long G = 1L << 30;
        const string pipe = "moveit-disk-0123456789abcdef0123456789abcdef";
        VolumeInfo V(string l, long total, long free, bool sys = false, string fs = "NTFS", BitLockerState bl = BitLockerState.Off, long min = -1, string kind = "Basic", DriveType t = DriveType.Fixed, bool ready = true, string style = "GPT", int parts = 3, int disk = 0)
            => new(l, "Data", fs, total, free, t, ready, sys, disk, kind, bl, min, style, parts);
        DiskLayout L(params VolumeInfo[] vs)
        {
            var lay = new DiskLayout { Detailed = true };
            foreach (var v in vs) lay.Volumes.Add(v);
            lay.Disks.Add(new DiskInfo(0, "Disk0", 1000 * G, 0, "GPT", 3, true, false, false));
            return lay;
        }
        var C = V("C", 1000 * G, 600 * G, sys: true, min: 300 * G);

        // ---- reader helpers ----
        if (DiskNative.Style(2) != "GPT" || DiskNative.Style(1) != "MBR" || DiskNative.Style(0) != "RAW") return "disk style words are wrong";
        if (DiskNative.Bus(17) != "NVMe" || DiskNative.Bus(7) != "USB" || DiskNative.Bus(999).Length != 0) return "bus words are wrong";
        if (DiskNative.Media(4) != "SSD" || DiskNative.Media(3) != "HDD" || DiskNative.Media(0).Length != 0) return "media words are wrong";
        if (DiskNative.Health(0) != "Healthy" || DiskNative.Health(5).Length != 0) return "an unknown health was shown as a state";
        if (DiskNative.PartKind("{C12A7328-F81F-11D2-BA4B-00A0C93EC93B}", 0) != "System" || DiskNative.PartKind("de94bba4-06d1-4d40-a16a-bfd50179d6ac", 7) != "Recovery"
            || DiskNative.PartKind("{E3C9E316-0B5C-4DB8-817D-F92DF00215AE}", 0) != "Reserved" || DiskNative.PartKind("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7", 0) != "Basic") return "a GPT partition kind is wrong";
        if (DiskNative.PartKind("{11111111-2222-3333-4444-555555555555}", 7) != "Unknown") return "an unknown GPT type was guessed as a data partition";
        if (DiskNative.PartKind("", 0x27) != "Recovery" || DiskNative.PartKind(null, 0xEF) != "System" || DiskNative.PartKind("", 7) != "Basic") return "an MBR partition kind is wrong";
        if (DiskNative.LetterOf(67) != "C" || DiskNative.LetterOf("d") != "D" || DiskNative.LetterOf(0).Length != 0 || DiskNative.LetterOf(null).Length != 0 || DiskNative.LetterOf(DBNull.Value).Length != 0 || DiskNative.LetterOf("CD").Length != 0) return "a drive letter was read wrongly";
        if (DiskNative.Num("123456789012") != 123456789012 || DiskNative.Num(null) != 0 || DiskNative.Num("abc") != 0 || DiskNative.Num(-5) != 0) return "a WMI number was read wrongly";

        // ---- joining the reading onto the basic drive list ----
        var lay0 = new DiskLayout();
        lay0.Volumes.Add(V("C", 100 * G, 50 * G, sys: true, bl: BitLockerState.Unknown, min: -1, disk: -1));
        lay0.Volumes.Add(V("E", 0, 0, fs: "", bl: BitLockerState.Unknown, ready: false, disk: -1));
        DiskNative.Apply(lay0,
            new[] { new DiskInfo(0, "Disk", 100 * G, 0, "GPT", 3, true, false, false, "SSD", "NVMe", "Healthy") },
            new[] { new DiskNative.RawPart("C", 0, "Basic", 20 * G, 0, "Healthy"), new DiskNative.RawPart("E", 0, "Basic", -1, 1, "") },
            new[] { new PartInfo(0, 1, "System", 100L << 20, ""), new PartInfo(0, 2, "Basic", 100 * G, "C") });
        var c0 = lay0.Vol("C"); var e0 = lay0.Vol("E");
        if (!lay0.Detailed || c0 == null || c0.Disk != 0 || c0.Bl != BitLockerState.Off || c0.MinSize != 20 * G || c0.DiskStyle != "GPT" || c0.DiskParts != 3 || c0.Health != "Healthy") return "the reading was not joined onto the drive";
        if (e0 == null || e0.Bl != BitLockerState.Locked) return "a drive that is not ready and encrypted was not marked locked";
        if (lay0.Partitions.Count != 2 || lay0.Partitions[0].Letter.Length != 0) return "a partition without a letter was lost";
        var lay1 = new DiskLayout();
        DiskNative.Apply(lay1, Array.Empty<DiskInfo>(), Array.Empty<DiskNative.RawPart>());
        if (lay1.Detailed || lay1.Note.Length == 0) return "no disks must give Detailed=false with a note (then no drive change is offered)";

        // ---- how much a drive can give ----
        var rc = DiskPlanner.RoomFor(C, L(C), false);
        if (!rc.Eligible || rc.Max != 450 * G || rc.Reserve != 150 * G) return "the Windows drive room is wrong: " + rc.Max / G + " GB";
        var rd = DiskPlanner.RoomFor(V("D", 500 * G, 100 * G), L(V("D", 500 * G, 100 * G)), false);
        if (!rd.Eligible || rd.Max != 67 * G) return "a drive with unknown Windows limit must give a cautious 90 % of the free room, got " + rd.Max / G + " GB";
        foreach (var bl in new[] { BitLockerState.On, BitLockerState.Unknown, BitLockerState.Locked })
            if (DiskPlanner.RoomFor(V("D", 500 * G, 300 * G, bl: bl), L(V("D", 500 * G, 300 * G, bl: bl)), false).Eligible) return "a drive with BitLocker " + bl + " could be shrunk";
        if (DiskPlanner.RoomFor(V("D", 500 * G, 300 * G, fs: "FAT32"), L(V("D", 500 * G, 300 * G, fs: "FAT32")), false).Eligible) return "a FAT32 drive could be shrunk";
        var usb = DiskPlanner.RoomFor(V("F", 500 * G, 300 * G, t: DriveType.Removable), L(), false);
        if (usb.Eligible || usb.Problem != null) return "a USB drive must be left out silently";
        var rec = DiskPlanner.RoomFor(V("R", 2 * G, 1 * G, kind: "Recovery"), L(), false);
        if (rec.Eligible || rec.Problem == null) return "a recovery partition could be shrunk or was left out without a reason";
        if (DiskPlanner.RoomFor(V("D", 100 * G, 3 * G), L(V("D", 100 * G, 3 * G)), false).Eligible) return "a drive with almost no free room was offered";
        var offline = L(V("D", 500 * G, 300 * G)); offline.Disks.Clear(); offline.Disks.Add(new DiskInfo(0, "Disk0", 500 * G, 0, "GPT", 3, false, true, false));
        if (DiskPlanner.RoomFor(offline.Volumes[0], offline, false).Eligible) return "a drive on an offline disk could be shrunk";
        var mbr = V("D", 500 * G, 300 * G, style: "MBR", parts: 4);
        if (!DiskPlanner.RoomFor(mbr, L(mbr), false).Eligible || DiskPlanner.RoomFor(mbr, L(mbr), true).Eligible) return "a full MBR disk: shrinking is fine, a new partition is not";
        if (DiskPlanner.RoomFor(V("D", 500 * G, 300 * G, disk: -1), L(V("D", 500 * G, 300 * G, disk: -1)), false).Eligible) return "a drive that is not matched to one disk was offered";

        // ---- shrink request ----
        var layC = L(C);
        var (s1, w1) = DiskPlanner.ProposeShrink(layC, "C", 100);
        if (s1 == null || s1.Bytes != 100 * G || s1.KeepFree != 150 * G || s1.Disk != 0 || s1.Letter != "C") return "a good shrink was refused: " + w1;
        if (DiskPlanner.ProposeShrink(layC, "C", 0).Proposal != null || DiskPlanner.ProposeShrink(layC, "C", -3).Proposal != null) return "a shrink of 0 GB or less was accepted";
        if (DiskPlanner.ProposeShrink(layC, "C", 451).Proposal != null || DiskPlanner.ProposeShrink(layC, "C", 450).Proposal == null) return "the shrink limit is not exactly what Windows allows";
        if (DiskPlanner.ProposeShrink(layC, "Q", 1).Proposal != null) return "an unknown drive was shrunk";
        layC.Detailed = false;
        if (DiskPlanner.ProposeShrink(layC, "C", 1).Proposal != null) return "a drive was shrunk without a disk layout";

        // ---- new drive request ----
        var layU = L(C); layU.Disks.Add(new DiskInfo(1, "Disk1", 1000 * G, 600 * G, "GPT", 0, false, false, false));
        var (n1, nw1) = DiskPlanner.ProposeNew(layU, 1, null, 100, "A'B");
        if (n1 == null || n1.ShrinkLetter != null || n1.NewSize != 100 * G || n1.Label != "A-B" || n1.Letter != "D" || n1.Disk != 1) return "a new drive from unallocated space was wrong: " + nw1;
        if (DiskPlanner.ProposeNew(layU, 1, null, 700, "x").Proposal != null || DiskPlanner.ProposeNew(layU, 5, null, 10, "x").Proposal != null) return "too big a drive, or a missing disk, was accepted";
        var layM = L(C); layM.Disks.Add(new DiskInfo(1, "Disk1", 1000 * G, 600 * G, "MBR", 4, false, false, false));
        if (DiskPlanner.ProposeNew(layM, 1, null, 10, "x").Proposal != null) return "a new drive was offered on a full MBR disk";
        var (n2, nw2) = DiskPlanner.ProposeNew(layU, 0, "C", 100, "x");
        if (n2 == null || n2.ShrinkLetter != "C" || n2.ShrinkBytes != 100 * G || n2.NewSize != 100 * G || n2.KeepFree != 150 * G) return "a new drive from a shrink was wrong: " + nw2;
        if (DiskPlanner.ProposeNew(layU, 0, "C", 451, "x").Proposal != null) return "a new drive took more than the drive can give";
        if (DiskPlanner.UnallocatedRoom(new DiskInfo(1, "d", 1000 * G, 5 * G + 64 * (1L << 20), "GPT", 0, false, false, false)) != 5 * G
            || DiskPlanner.UnallocatedRoom(new DiskInfo(1, "d", 1000 * G, 500L << 20, "GPT", 0, false, false, false)) != 0
            || DiskPlanner.UnallocatedRoom(new DiskInfo(1, "d", 1000 * G, 600 * G, "GPT", 0, false, true, false)) != 0) return "unallocated room is wrong";
        // the migration offer never takes more from a drive than this tool allows
        var offer = new MigrationOffer("OLD-PC", "Windows", "C", new[] { new SourceGroup("C", 100 * G, 10, 500 * G) }, new Dictionary<string, long>(), 0);
        var (mp, _) = PlacementEngine.ProposeNewDrive(offer, L(C));
        if (mp.Count != 1 || mp[0].ShrinkBytes > DiskPlanner.RoomFor(C, L(C), true).Max) return "the migration offer takes more than the disk tool allows";

        // ---- words ----
        if (!DiskPlanner.DiskTitle(new DiskInfo(2, "Samsung", 500 * G, 0, "GPT", 3, true, false, false, "SSD", "NVMe", "Healthy")).Contains("Disk 2") || !DiskPlanner.DiskTitle(new DiskInfo(2, "x", 1, 0, "MBR", 1, false, true, true)).Contains("offline")) return "the disk title is wrong";
        if (!DiskPlanner.PartLine(new PartInfo(0, 1, "Recovery", 1 * G, "")).Contains("Recovery") || DiskPlanner.PartLine(new PartInfo(0, 1, "Weird", 1 * G, "")).Contains("Weird")) return "the partition words are wrong";
        if (DiskPlanner.ShrinkSteps(s1).Count != 3 || !DiskPlanner.ShrinkSteps(s1)[0].Contains("C:")) return "the shrink preview is wrong";

        // ---- the elevated scripts ----
        string shrinkScript = ShrinkRunner.BuildScript(s1, pipe);
        foreach (var banned in new[] { "Remove-Partition", "Clear-Disk", "Initialize-Disk", "diskpart", "Format-Volume", "New-Partition", "Set-Content", "-Force:$true" })
            if (shrinkScript.Contains(banned)) return "the shrink script contains " + banned;
        if (System.Text.RegularExpressions.Regex.Matches(shrinkScript, "Resize-Partition").Count != 1) return "the shrink script must resize exactly one partition";
        if (!shrinkScript.Contains("NamedPipeClientStream") || !shrinkScript.Contains("BitLocker") || !shrinkScript.Contains("recovery or system partition")) return "the shrink script lost a safety check or its answer channel";
        var driveScript = PartitionRunner.BuildScript(new NewDriveProposal(1, "C", 100 * G, 100 * G, 100 * G, "E", "OLD-PC", "x", false, 20 * G), pipe, false, "i", "", 20 * G);
        const string bitlockerCheck = "Get-BitLockerVolume -MountPoint ($src+':')";
        if (!shrinkScript.Contains(bitlockerCheck) || !driveScript.Contains(bitlockerCheck)) return "the shrink script and the new drive script no longer check BitLocker the same way";
        if (!ElevatedPs.Fits(shrinkScript) || !ElevatedPs.Fits(driveScript)) return "a disk script does not fit in one command line";
        foreach (var bad in new[] { s1 with { Letter = "C:" }, s1 with { Letter = "c" }, s1 with { Letter = "A;B" }, s1 with { Bytes = 1000 }, s1 with { Disk = -1 }, s1 with { KeepFree = -1 } })
        { try { ShrinkRunner.BuildScript(bad, pipe); return "a bad value reached the shrink script: " + bad; } catch (ArgumentException) { } }
        foreach (var badPipe in new[] { @"C:\t\r.json", "moveit-disk-ABC", "..\\x", "moveit-disk-0123456789abcdef0123456789abcde", "" })
        {
            if (DiskElevated.PipeRx.IsMatch(badPipe)) return "a bad pipe name was accepted: " + badPipe;
            try { ShrinkRunner.BuildScript(s1, badPipe); return "a bad pipe name reached the shrink script: " + badPipe; } catch (ArgumentException) { }
        }
        if (!DiskElevated.PipeRx.IsMatch(DiskElevated.NewPipeName())) return "a new pipe name does not match its own rule";

        // ---- gating ----
        if (StoreEdition.State(StoreFeature.DiskChange, true) != FeatureState.NeedsPermission || !StoreEdition.Allows(StoreFeature.DiskChange, true)) return "the Store edition must offer drive changes with permission";
        if (StoreEdition.NeedsAdmin(StoreFeature.DiskChange, true, false)) return "drive changes must never ask the person to restart Move It as administrator";
        return null;
    }
}
