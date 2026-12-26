namespace MoveIt;

// Self-check for the Store edition's driver reading (DriverInventory.cs, DriverDevices.Shape, GearScan.GpusFromInventory). Pure logic, no Windows calls: it runs on any PC.
public static partial class SelfTest
{
    static string? DriverInventoryCheck()
    {
        // hardware ids come as one Windows multi-string; the vendor number is found inside them
        var ids = DriverFacts.SplitMulti("PCI\\VEN_10de&DEV_2504&SUBSYS_1\0PCI\\VEN_10DE&DEV_2504\0\0");
        if (ids.Length != 2) return "multi-string read as " + ids.Length + " items, expected 2";
        if (DriverFacts.VendorOf(ids) != "10DE") return "vendor number not found: " + DriverFacts.VendorOf(ids);
        if (DriverFacts.VendorOf(new[] { "ACPI\\PNP0C0A" }).Length != 0) return "a vendor number was invented";
        if (!DriverFacts.HardwareMatches(ids, " pci\\ven_10de&dev_2504 ") || DriverFacts.HardwareMatches(ids, "PCI\\VEN_10DE&DEV_9999") || DriverFacts.HardwareMatches(ids, "")) return "hardware id match is wrong";

        // dates: a real FILETIME gives yyyy-MM-dd, nothing and nonsense give an empty text
        if (DriverFacts.FromFileTime(new DateTime(2023, 5, 6, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc()) != "2023-05-06") return "driver date not read";
        if (DriverFacts.FromFileTime(0).Length != 0 || DriverFacts.FromFileTime(-5).Length != 0 || DriverFacts.FromFileTime(long.MaxValue).Length != 0) return "an impossible driver date was shown";

        // versions: only plain dotted numbers are compared; anything else is "cannot tell", never "older"
        if (DriverFacts.CompareVersions("31.0.101.4502", "31.0.101.4146") != 1 || DriverFacts.CompareVersions("1.2", "1.10") != -1 || DriverFacts.CompareVersions("1.0", "1.0.0") != 0) return "version compare is wrong";
        if (DriverFacts.CompareVersions("abc", "1.0") != null || DriverFacts.CompareVersions("1.0", "") != null) return "an unclear version was compared";

        // problem text is a plain sentence without a code; unknown codes still get an honest sentence
        if (DriverFacts.ProblemText(0) != "Working") return "working device not recognised";
        foreach (uint c in new uint[] { 1, 10, 14, 22, 28, 43, 48, 52, 999 })
        {
            var t = DriverFacts.ProblemText(c);
            if (t.Length < 20 || t.Any(char.IsDigit)) return "problem text for code " + c + " is not plain: " + t;
        }

        // the shared list: wrong classes, virtual and Microsoft parts are hidden, a device name is listed once, the graphics card comes first, problems pass through
        var raw = new List<DeviceDriver>
        {
            new("Realtek Audio", "Realtek", "6.0.1", "2022-01-01", "MEDIA"),
            new("NVIDIA GeForce RTX 3060", "NVIDIA", "31.0.15.4601", "2024-02-02", "Display", "NVIDIA", new[] { "PCI\\VEN_10DE&DEV_2504" }, 0, "PCI\\X"),
            new("nvidia geforce rtx 3060", "NVIDIA", "31.0.15.4601", "2024-02-02", "DISPLAY"),
            new("Microsoft Basic Display Adapter", "Microsoft", "10.0", "2020-01-01", "DISPLAY"),
            new("Hyper-V Virtual Ethernet", "Microsoft", "10.0", "2020-01-01", "NET"),
            new("Some Hard Disk", "Acme", "1.0", "2020-01-01", "DiskDrive"),
            new("Broken Wi-Fi Card", "Acme", "", "", "Net", "", null, 28),
        };
        var shaped = DriverDevices.Shape(raw);
        if (shaped.Count != 3) return "device list has " + shaped.Count + " rows, expected 3: " + string.Join(", ", shaped.Select(x => x.Name));
        if (!shaped[0].Name.StartsWith("NVIDIA", StringComparison.Ordinal)) return "the graphics card is not first";
        if (shaped.Single(x => x.Name == "Broken Wi-Fi Card").Problem != 28) return "a device problem was lost";

        // graphics cards from the native list: vendor number first, a name as the fallback, a Microsoft adapter is never a maker app
        var gpus = GearScan.GpusFromInventory(new List<DeviceDriver>
        {
            new("Intel(R) UHD Graphics", "Intel Corporation", "31.0.101.4502", "2024-01-01", "Display", "Intel", new[] { "PCI\\VEN_8086&DEV_9A49" }),
            new("NVIDIA GeForce RTX 3060", "NVIDIA", "31.0.15.4601", "2024-02-02", "Display", "NVIDIA", new[] { "PCI\\VEN_10DE&DEV_2504" }),
            new("AMD Radeon(TM) Graphics", "Advanced Micro Devices", "31.0.1", "2024-01-01", "Display"),
            new("Microsoft Basic Display Adapter", "Microsoft", "10.0", "2020-01-01", "Display"),
            new("Intel Wi-Fi 6", "Intel", "22.0", "2023-01-01", "Net", "", new[] { "PCI\\VEN_8086&DEV_1" }),
        });
        if (gpus.Count != 3 || gpus[0].App.Key != "nvidia" || gpus[^1].App.Key != "intel" || gpus.All(g => g.App.Key != "amd")) return "graphics cards were read as: " + string.Join(", ", gpus.Select(g => g.App.Key));

        // gating: looking is allowed in both editions, installing is allowed in both (behind the Windows administrator question), and the Store edition needs no administrator for looking
        if (!StoreEdition.Allows(StoreFeature.DriverScan, true) || !StoreEdition.Allows(StoreFeature.DriverScan, false)) return "driver scan is not allowed";
        if (!StoreEdition.Allows(StoreFeature.DriverInstall, true) || !StoreEdition.Allows(StoreFeature.DriverInstall, false)) return "driver install gate is wrong (it must be the same in every edition)";
        if (StoreEdition.NeedsAdmin(StoreFeature.DriverScan, true, false)) return "the driver scan asks for administrator permission";
        return null;
    }
}
