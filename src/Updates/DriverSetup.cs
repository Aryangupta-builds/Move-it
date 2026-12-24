using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

// "Set up my graphics card and accessories" (Settings > Auto updater for drivers).
// A graphics driver (NVIDIA, Intel, AMD) and the driver apps of keyboards / mice / headsets (Logitech, Razer, Corsair ...) do NOT come from Windows Update.
// They come from the maker. So MOVE IT does this, step by step:
//   1. finds out which graphics cards and which accessory brands this PC really has (PCI / USB vendor numbers, never a guess from the PC's brand),
//   2. downloads the maker's own app with winget (Microsoft's package manager; it fetches the maker's signed installer) and starts its setup,
//   3. tells the person the last click(s) inside the maker's app (that is where the driver itself is chosen and installed),
//   4. keeps the maker's app up to date later (the automatic switch), and the maker's app keeps the driver up to date.
// If winget does not know a package on this PC, the official page of the maker opens instead. Nothing is installed from anywhere else.
public sealed record GearApp(string Key, string Kind, string Name, string AppName, string WingetId, string Url, string[] Exes, string[] Hint);

// one thing found on this PC: a graphics card or an accessory brand, with the app that belongs to it
public sealed record GearFound(GearApp App, string Device, string Detail);

public static class GearCatalog
{
    // Old graphics cards that the maker's app no longer supports. Returns the honest sentence for the card, or null for a normal card.
    // Only cards we are sure about: Intel HD Graphics 2000/3000 (last driver 9.17.10.4459), GeForce 400-700 (legacy driver branch), Radeon HD (legacy).
    public static string? LegacyNote(string key, string device)
    {
        if (string.IsNullOrWhiteSpace(device)) return null;
        if (key == "intel" && System.Text.RegularExpressions.Regex.IsMatch(device, @"HD Graphics\s*(2000|3000)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "Intel does not make newer drivers for this old graphics card, so Intel Driver & Support Assistant cannot update it. The driver Windows already has is the last one.";
        if (key == "nvidia" && System.Text.RegularExpressions.Regex.IsMatch(device, @"GeForce\s+(GT|GTX|GTS)\s*[4-7]\d\d\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "NVIDIA moved this old card to a legacy driver. The NVIDIA App does not support it. Open NVIDIA's page to get the legacy driver.";
        if (key == "amd" && System.Text.RegularExpressions.Regex.IsMatch(device, @"Radeon\s+HD\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "AMD moved this old card to legacy drivers. Open AMD's page to get the last driver for it.";
        return null;
    }

    // Kind: "gpu" or "gear". Exes: where the app's program file usually is (used to see "already installed" and to open the app).
    // Hint: the last steps inside the maker's app, shown to the person.
    static readonly string PF = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static readonly string PF86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    public static readonly GearApp Nvidia = new("nvidia", "gpu", "NVIDIA", "NVIDIA App", "", "https://www.nvidia.com/en-us/software/nvidia-app/",   // no winget package exists for the NVIDIA App (winget-pkgs cannot validate it), so the official page opens instead
        new[] { Path.Combine(PF, "NVIDIA Corporation", "NVIDIA app", "CEF", "NVIDIA app.exe"), Path.Combine(PF, "NVIDIA Corporation", "NVIDIA App", "CEF", "NVIDIA App.exe") },
        new[] { "Open the NVIDIA App. Skip the sign-in if it asks, it is not needed for drivers.", "Go to the Drivers tab and press Download on the newest driver.", "Choose Express Installation. The screen may go black for a moment.", "Restart the laptop when it asks." });

    public static readonly GearApp Intel = new("intel", "gpu", "Intel", "Intel Driver & Support Assistant", "Intel.IntelDriverAndSupportAssistant", "https://www.intel.com/content/www/us/en/support/detect.html",
        new[] { Path.Combine(PF86, "Intel", "Driver and Support Assistant", "DSATray.exe"), Path.Combine(PF, "Intel", "Driver and Support Assistant", "DSATray.exe") },
        new[] { "Open Intel Driver & Support Assistant from the Start menu. It opens in your browser.", "Press Scan. It lists the Intel drivers that have an update.", "Press Download all, then Install. The screen may flicker.", "Restart the laptop when it asks." });

    // AMD has no installer that winget can fetch (the file name changes with every release), so the official page opens with the exact steps.
    public static readonly GearApp Amd = new("amd", "gpu", "AMD", "AMD Software: Adrenalin Edition", "", "https://www.amd.com/en/support/download/drivers.html",
        new[] { Path.Combine(PF, "AMD", "CNext", "CNext", "RadeonSoftware.exe") },
        new[] { "On the AMD page choose Download Windows Drivers under AMD Software: Auto-Detect and Install Tool, then run the downloaded file.", "It finds your Radeon graphics and installs the Adrenalin driver. Choose the recommended driver.", "Restart the laptop when it asks.", "Later, open AMD Software: Adrenalin Edition. It shows a message when a newer driver is ready." });

    public static readonly GearApp[] Gear =
    {
        new("logitech-g", "gear", "Logitech G", "Logitech G HUB", "Logitech.GHUB", "https://www.logitechg.com/en-in/innovation/g-hub.html", new[] { Path.Combine(PF, "LGHUB", "lghub.exe") },
            new[] { "Open G HUB and let it finish its first start.", "Choose your device, then look for the Firmware or Update message.", "Install the update if one is shown." }),
        new("logitech", "gear", "Logitech", "Logitech Options+", "Logitech.OptionsPlus", "https://www.logitech.com/en-in/software/logi-options-plus.html", new[] { Path.Combine(PF, "LogiOptionsPlus", "logioptionsplus.exe") },
            new[] { "Open Logi Options+ and pick your mouse or keyboard.", "Look for the Update or Firmware message and install it." }),
        new("razer", "gear", "Razer", "Razer Synapse", "RazerInc.RazerInstaller.Synapse4", "https://www.razer.com/synapse-3", new[] { Path.Combine(PF86, "Razer", "Synapse3", "WPFUI", "Framework", "Razer Synapse 3 Host", "Razer Synapse 3.exe") },
            new[] { "Open Razer Synapse and sign in (Razer needs an account for this app).", "Choose your device and install the firmware update if one is shown." }),
        new("corsair", "gear", "Corsair", "Corsair iCUE", "Corsair.iCUE.5", "https://www.corsair.com/us/en/s/downloads", new[] { Path.Combine(PF, "Corsair", "Corsair iCUE5 Software", "iCUE.exe"), Path.Combine(PF86, "Corsair", "CORSAIR iCUE 4 Software", "iCUE.exe") },
            new[] { "Open iCUE and let it detect your devices.", "Open the device and install the firmware update if one is shown." }),
        new("steelseries", "gear", "SteelSeries", "SteelSeries GG", "SteelSeries.GG", "https://steelseries.com/gg", new[] { Path.Combine(PF, "SteelSeries", "GG", "SteelSeriesGG.exe") },
            new[] { "Open SteelSeries GG and let it detect your devices.", "Install the update if one is shown for your device." }),
        new("hyperx", "gear", "HyperX", "HyperX NGENUITY", "", "https://hyperx.com/", Array.Empty<string>(),
            new[] { "On the HyperX page search for NGENUITY and install it (it is a free app).", "Open NGENUITY, choose your device and install the update if one is shown." }),
        new("coolermaster", "gear", "Cooler Master", "Cooler Master MasterPlus+", "", "https://www.coolermaster.com/", Array.Empty<string>(),
            new[] { "On the Cooler Master page open Support, search your product and download the software and firmware.", "Run the downloaded installer, then open the app." }),
        new("glorious", "gear", "Glorious", "Glorious Core", "", "https://www.gloriousgaming.com/pages/software", Array.Empty<string>(),
            new[] { "Download Glorious Core from the Glorious page and run it.", "Choose your device and install the firmware update if one is shown." }),
        new("cosmicbyte", "gear", "Cosmic Byte", "Cosmic Byte software", "", "https://www.cosmicbyte.in/", Array.Empty<string>(),
            new[] { "On the Cosmic Byte page open Support / Downloads and choose your product.", "Download its software or driver and run it.", "Cosmic Byte gives updates as new downloads, so check the page again now and then." }),
        new("redragon", "gear", "Redragon", "Redragon software", "", "https://www.redragonzone.com/", Array.Empty<string>(),
            new[] { "On the Redragon page open Downloads and choose your product.", "Download its software or driver and run it." }),
        new("antesports", "gear", "Ant Esports", "Ant Esports software", "", "https://www.antesports.com/", Array.Empty<string>(),
            new[] { "On the Ant Esports page open Downloads / Support and choose your product.", "Download its software or driver and run it." }),
        new("zebronics", "gear", "Zebronics", "Zebronics software", "", "https://zebronics.com/", Array.Empty<string>(),
            new[] { "On the Zebronics page open Downloads / Support and choose your product.", "Download its software or driver and run it." }),
        new("rog", "gear", "ASUS ROG", "ASUS Armoury Crate", "", "https://rog.asus.com/armoury-crate/", Array.Empty<string>(),
            new[] { "Download Armoury Crate from the ASUS page and run it.", "Open it and use Update Center to install the updates." }),
        new("msi", "gear", "MSI", "MSI Center", "", "https://www.msi.com/Landing/MSI-Center", Array.Empty<string>(),
            new[] { "Download MSI Center from the MSI page and run it.", "Open it and use Live Update to install the updates." }),
        new("roccat", "gear", "ROCCAT / Turtle Beach", "Turtle Beach Swarm II", "", "https://www.turtlebeach.com/pages/swarm-ii", Array.Empty<string>(),
            new[] { "Download Swarm II from the Turtle Beach page and run it.", "Choose your device and install the update if one is shown." }),
    };

    public static GearApp? ByKey(string key) => key == "nvidia" ? Nvidia : key == "intel" ? Intel : key == "amd" ? Amd : Gear.FirstOrDefault(g => g.Key == key);

    // winget ids of every maker app above: the automatic mode keeps these up to date
    public static string[] WingetIds() => new[] { Nvidia, Intel, Amd }.Concat(Gear).Select(g => g.WingetId).Where(i => i.Length > 0).ToArray();

    // the program file of the app when it is installed, otherwise null
    public static string? InstalledExe(GearApp a) => a.Exes.FirstOrDefault(File.Exists);

    public static void Open(GearApp a)
    {
        var exe = InstalledExe(a);
        try
        {
            if (exe != null) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(a.Url) { UseShellExecute = true });
        }
        catch { }
    }
}

public static class GearScan
{
    // USB vendor numbers that belong to ONE accessory maker -> catalog key. Shared numbers are left out on purpose (0951 is every Kingston stick, 0B05 is every
    // ASUS laptop's inside parts, 258A is a chip maker used by many brands): those brands are found by the device name below.
    static readonly Dictionary<string, string> Vid = new(StringComparer.OrdinalIgnoreCase)
    {
        ["046D"] = "logitech", ["1532"] = "razer", ["1B1C"] = "corsair", ["1038"] = "steelseries", ["2516"] = "coolermaster"
    };

    // words in a device name -> catalog key (cheap brands often use another maker's chip, so their name is the only sign)
    static readonly (string Word, string Key)[] Names =
    {
        ("cosmic byte", "cosmicbyte"), ("cosmicbyte", "cosmicbyte"), ("redragon", "redragon"), ("ant esports", "antesports"), ("zebronics", "zebronics"),
        ("hyperx", "hyperx"), ("glorious", "glorious"), ("cooler master", "coolermaster"), ("razer", "razer"), ("corsair", "corsair"), ("steelseries", "steelseries"),
        ("logitech", "logitech"), ("roccat", "roccat"), ("turtle beach", "roccat"), ("rog ", "rog"), ("asus rog", "rog")
    };

    static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    static async Task<string> Ps(string script, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Encode(script) }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("PowerShell could not be started.");
        var o = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(60));
        try { await p.WaitForExitAsync(to.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; return ""; }
        return (await o).Trim();
    }

    static List<JsonElement> Rows(string json)
    {
        var res = new List<JsonElement>();
        if (json.Length == 0) return res;
        try
        {
            using var d = JsonDocument.Parse(json);
            if (d.RootElement.ValueKind == JsonValueKind.Array) foreach (var e in d.RootElement.EnumerateArray()) res.Add(e.Clone());
            else if (d.RootElement.ValueKind == JsonValueKind.Object) res.Add(d.RootElement.Clone());
        }
        catch { }
        return res;
    }

    static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    // graphics cards: the PCI vendor number says who made the chip (10DE NVIDIA, 1002 AMD, 8086 Intel). A laptop with two cards gives two answers.
    public static async Task<List<GearFound>> GpusAsync(CancellationToken ct)
    {
        var res = new List<GearFound>();
        var json = await Ps("Get-CimInstance Win32_VideoController | Select-Object Name,PNPDeviceID,DriverVersion | ConvertTo-Json -Compress", ct);
        foreach (var e in Rows(json))
        {
            string name = S(e, "Name"), id = S(e, "PNPDeviceID"), ver = S(e, "DriverVersion");
            var m = Regex.Match(id, @"VEN_([0-9A-Fa-f]{4})");
            string ven = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
            GearApp? app = ven switch { "10DE" => GearCatalog.Nvidia, "1002" => GearCatalog.Amd, "8086" => GearCatalog.Intel, _ => null };
            if (app == null)
            {
                var n = name.ToLowerInvariant();
                app = n.Contains("nvidia") || n.Contains("geforce") ? GearCatalog.Nvidia : n.Contains("radeon") || n.Contains("amd") ? GearCatalog.Amd : n.Contains("intel") ? GearCatalog.Intel : null;
            }
            if (app == null || res.Any(r => r.App.Key == app.Key)) continue;   // Microsoft Basic Display / remote adapters are skipped
            res.Add(new GearFound(app, name, ver.Length > 0 ? "Driver " + ver : ""));
        }
        // a dedicated card first, the small Intel one last
        return res.OrderBy(r => r.App.Key == "intel" ? 1 : 0).ToList();
    }

    /// Store edition: graphics cards from the native device list (vendor number in the hardware id first, the name as the fallback). No PowerShell. Pure (testable).
    public static List<GearFound> GpusFromInventory(IEnumerable<DeviceDriver> devices)
    {
        var res = new List<GearFound>();
        foreach (var d in devices)
        {
            if (!string.Equals(d.Class, "DISPLAY", StringComparison.OrdinalIgnoreCase)) continue;
            GearApp? app = DriverFacts.VendorOf(d.HardwareIds ?? Array.Empty<string>()) switch { "10DE" => GearCatalog.Nvidia, "1002" => GearCatalog.Amd, "8086" => GearCatalog.Intel, _ => null };
            if (app == null)
            {
                var n = (d.Maker + " " + d.Name).ToLowerInvariant();
                app = n.Contains("nvidia") || n.Contains("geforce") ? GearCatalog.Nvidia : n.Contains("radeon") || n.Contains("amd") ? GearCatalog.Amd : n.Contains("intel") ? GearCatalog.Intel : null;
            }
            if (app == null || res.Any(r => r.App.Key == app.Key)) continue;   // Microsoft Basic Display / remote adapters are skipped
            res.Add(new GearFound(app, d.Name, d.Version.Length > 0 ? "Driver " + d.Version : ""));
        }
        return res.OrderBy(r => r.App.Key == "intel" ? 1 : 0).ToList();
    }

    // keyboards, mice, headsets and other USB gear: vendor number first, then the device name
    public static async Task<List<GearFound>> GearAsync(CancellationToken ct)
    {
        var res = new Dictionary<string, (GearApp App, List<string> Names)>();
        var json = await Ps("Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match '^(USB|HID)\\\\VID_' } | Select-Object FriendlyName,InstanceId,Manufacturer | ConvertTo-Json -Compress", ct);
        foreach (var e in Rows(json))
        {
            string name = S(e, "FriendlyName"), id = S(e, "InstanceId"), mk = S(e, "Manufacturer");
            string key = "";
            var m = Regex.Match(id, @"VID_([0-9A-Fa-f]{4})");
            if (m.Success && Vid.TryGetValue(m.Groups[1].Value, out var k)) key = k;
            var text = (name + " " + mk + " ").ToLowerInvariant();
            foreach (var (w, kk) in Names) if (text.Contains(w)) { key = kk; break; }
            if (key == "") continue;
            if (key == "logitech" && Regex.IsMatch(name, @"\bG\s?\d{2,3}\b|G PRO|Lightspeed|Superlight|Gaming", RegexOptions.IgnoreCase)) key = "logitech-g";
            var app = GearCatalog.ByKey(key); if (app == null) continue;
            if (!res.TryGetValue(app.Key, out var t)) res[app.Key] = t = (app, new List<string>());
            var nm = name.Length > 0 ? name : app.Name;
            if (!t.Names.Contains(nm) && t.Names.Count < 3) t.Names.Add(nm);
        }
        return res.Values.Select(t => new GearFound(t.App, string.Join(", ", t.Names), "")).ToList();
    }
}
