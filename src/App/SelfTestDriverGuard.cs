namespace MoveIt;

// Self-check for DriverGuard.cs. Pure logic, no Windows calls: it runs on any PC.
public static partial class SelfTest
{
    static string? DriverGuardCheck()
    {
        DriverItem Item(string title, string cls, string model = "") => new("11111111-1111-1111-1111-111111111111", title, "", model, cls, "", 0);
        if (DriverGuard.Grade(Item("Intel - Firmware - 1.0", "Firmware")).Level != DriverRisk.High) return "a firmware update was not marked High";
        if (DriverGuard.Grade(Item("Dell - BIOS update", "System")).Level != DriverRisk.High) return "a BIOS update was not marked High";
        if (DriverGuard.Grade(Item("Intel Rapid Storage Technology", "SCSIAdapter")).Level != DriverRisk.High) return "a storage controller was not marked High";
        if (DriverGuard.Grade(Item("NVIDIA - Display", "Display")).Level != DriverRisk.Careful) return "a graphics driver was not marked Careful";
        if (DriverGuard.Grade(Item("Realtek - Net", "Net")).Level != DriverRisk.Careful) return "a network driver was not marked Careful";
        if (DriverGuard.Grade(Item("Logitech - HIDClass", "HIDClass")).Level != DriverRisk.Normal) return "a mouse driver was not marked Normal";
        var (inst, held) = DriverGuard.SplitForAuto(new[] { Item("a", "Display"), Item("b", "Firmware"), Item("c", "Camera") });
        if (inst.Count != 2 || held.Count != 1 || held[0].Class != "Firmware") return "automatic mode did not hold back only the High risk driver";

        var bad = DriverGuard.ParsePreflight("{\"Reboot\":true,\"OnBattery\":true,\"Charge\":10,\"WuStart\":\"Disabled\",\"Free\":524288000}");
        if (bad.Ok || bad.Blockers.Count != 4) return "preflight: expected 4 blockers, got " + bad.Blockers.Count;
        var warn = DriverGuard.ParsePreflight("{\"Reboot\":false,\"OnBattery\":true,\"Charge\":60,\"WuStart\":\"Manual\",\"Free\":3221225472}");
        if (!warn.Ok || warn.Warnings.Count != 2) return "preflight: expected 0 blockers and 2 warnings";
        if (!DriverGuard.ParsePreflight("not json").Ok) return "preflight: an unreadable answer must not block";

        if (!DriverGuard.IsInstalled(2) || !DriverGuard.IsInstalled(3) || DriverGuard.IsInstalled(4) || DriverGuard.IsInstalled(5)) return "result codes 2/3 are installed, 4/5 are not";
        if (!DriverGuard.Explain(4, unchecked((int)0x80072EE2)).Contains("internet")) return "network error code not explained";
        var pr = DriverGuard.ParseProgressLine("STEP|2|3|install|Intel Wi-Fi driver");
        if (pr == null || pr.Index != 2 || pr.Total != 3 || pr.Phase != "install" || pr.Title != "Intel Wi-Fi driver") return "progress line not read";
        if (DriverGuard.ParseProgressLine("garbage") != null) return "a bad progress line was accepted";

        var now = new DateTime(2026, 12, 18);
        var names = new[] { "20261217-100000", "20261216-100000", "20261215-100000", "20261214-100000", "20261213-100000", "20261212-100000", "20260101-100000", "notes" };
        var del = DriverGuard.BackupsToDelete(names, now);
        if (!del.Contains("20261212-100000") || !del.Contains("20260101-100000")) return "old or surplus backups were not selected";
        if (del.Contains("20261217-100000") || del.Contains("notes")) return "a new backup or a foreign folder was selected for deletion";
        return null;
    }
}
