using System.Diagnostics;
using System.Text.Json;

namespace MoveIt;

// "Your devices": lists the graphics card, keyboard, mouse, sound, network and other parts with their driver version, and says where the
// newer driver really comes from. A GPU driver (NVIDIA, AMD, Intel) comes from the GPU maker, not from Windows Update.
// MOVE IT only reads the list and opens the official page. It never downloads or installs a driver from here.
public sealed record DeviceDriver(string Name, string Maker, string Version, string Date, string Class, string Provider = "", string[]? HardwareIds = null, uint Problem = 0, string InstanceId = "");
public sealed record DriverSource(string Label, string Url);

public static class DriverDevices
{
    public static string Pc = "";   // e.g. "HP HP 650 Notebook PC", filled by Read()

    static string Ps(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script.Replace("\"", "\\\"") + "\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(45000);
        return o.Trim();
    }

    static IEnumerable<JsonElement> Items(string json)
    {
        if (json.Length == 0) yield break;
        using var d = JsonDocument.Parse(json);
        var list = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement.EnumerateArray().Select(x => x.Clone()).ToList() : new List<JsonElement> { d.RootElement.Clone() };
        foreach (var e in list) yield return e;
    }
    static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";

    // Direct build: PowerShell (unchanged). Store edition: the native SetupAPI reader (DriverInventory.cs), which starts no other program.
    public static Task<List<DeviceDriver>> ReadAsync(CancellationToken ct) => StoreEdition.IsStore ? ReadNativeAsync(ct) : ReadPowerShellAsync(ct);

    static Task<List<DeviceDriver>> ReadNativeAsync(CancellationToken ct) => Task.Run(() =>
    {
        Pc = DriverInventory.PcName();
        return Shape(DriverInventory.Read(ct)
            .Where(h => h.DriverVersion.Length > 0 || h.ProblemCode != 0)   // a device with no driver and no problem is nothing to show
            .Select(h => new DeviceDriver(h.Name, h.Maker, h.DriverVersion, h.DriverDate, h.Class, h.DriverProvider, h.HardwareIds, h.ProblemCode, h.InstanceId)));
    }, ct);

    static Task<List<DeviceDriver>> ReadPowerShellAsync(CancellationToken ct) => Task.Run(() =>
    {
        try { var cs = Items(Ps("Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer,Model | ConvertTo-Json -Compress")).FirstOrDefault(); if (cs.ValueKind == JsonValueKind.Object) Pc = (S(cs, "Manufacturer") + " " + S(cs, "Model")).Trim(); } catch { }
        var res = new List<DeviceDriver>();
        var json = Ps("Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceName -and ($_.DeviceClass -in 'DISPLAY','KEYBOARD','MOUSE','MEDIA','NET','BLUETOOTH','HIDCLASS','CAMERA','IMAGE','SYSTEM') } | Select-Object DeviceName,Manufacturer,DriverVersion,@{n='D';e={if($_.DriverDate){$_.DriverDate.ToString('yyyy-MM-dd')}else{''}}},DeviceClass | ConvertTo-Json -Compress");
        ct.ThrowIfCancellationRequested();
        foreach (var e in Items(json))
            res.Add(new DeviceDriver(S(e, "DeviceName"), S(e, "Manufacturer"), S(e, "DriverVersion"), S(e, "D"), S(e, "DeviceClass")));
        return Shape(res);
    }, ct);

    /// pure (testable): the one list both readers feed. One row per device name; graphics card first, then keyboard / mouse, then the rest. Microsoft's own generic parts (hubs, virtual adapters) are hidden.
    public static List<DeviceDriver> Shape(IEnumerable<DeviceDriver> res)
    {
        string[] order = { "DISPLAY", "KEYBOARD", "MOUSE", "HIDCLASS", "MEDIA", "NET", "BLUETOOTH", "CAMERA", "IMAGE", "SYSTEM" };
        return res.Where(x => DriverFacts.ShownClasses.Contains(x.Class) && x.Name.Length > 0).Where(x => !x.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && !x.Name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) && !x.Name.Contains("Generic", StringComparison.OrdinalIgnoreCase))
                  .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                  .OrderBy(x => { var i = Array.IndexOf(order, x.Class.ToUpperInvariant()); return i < 0 ? 99 : i; }).ThenBy(x => x.Name).Take(40).ToList();
    }

    static string Maker(string text)
    {
        var t = text.ToLowerInvariant();
        foreach (var m in new[] { "nvidia", "amd", "advanced micro", "ati ", "intel", "realtek", "qualcomm", "mediatek", "broadcom", "logitech", "razer", "corsair", "steelseries" })
            if (t.Contains(m)) return m.Trim();
        return "";
    }

    public static DriverSource SourceFor(DeviceDriver d)
    {
        var who = Maker(d.Maker + " " + d.Name);
        switch (who)
        {
            case "nvidia": return new("NVIDIA (the NVIDIA App)", "https://www.nvidia.com/en-us/software/nvidia-app/");
            case "amd": case "advanced micro": case "ati": return new("AMD (Adrenalin driver)", "https://www.amd.com/en/support/download/drivers.html");
            case "intel": return new("Intel (Driver & Support Assistant)", "https://www.intel.com/content/www/us/en/support/detect.html");
            case "logitech": return new("Logitech support", "https://support.logi.com/");
            case "razer": return new("Razer Synapse", "https://www.razer.com/synapse-3");
        }
        // Realtek, Qualcomm, MediaTek, Broadcom and most keyboards / mice: the laptop maker ships the tested version
        var pc = Pc.ToLowerInvariant();
        if (pc.Contains("hewlett") || pc.StartsWith("hp")) return new("HP support (your model)", "https://support.hp.com/drivers");
        if (pc.Contains("dell")) return new("Dell support (your model)", "https://www.dell.com/support/home");
        if (pc.Contains("lenovo")) return new("Lenovo support (your model)", "https://support.lenovo.com/");
        if (pc.Contains("asus")) return new("ASUS download centre", "https://www.asus.com/support/download-center/");
        if (pc.Contains("acer")) return new("Acer support", "https://www.acer.com/support");
        if (pc.Contains("micro-star") || pc.Contains("msi")) return new("MSI support", "https://www.msi.com/support");
        return new("Windows Update", "ms-settings:windowsupdate");
    }
}

// The maker's own driver app for a graphics card. MOVE IT downloads + starts the official installer (through winget, Microsoft's package manager,
// which fetches the maker's signed installer). The user does the setup once; after that the maker's app keeps the driver up to date by itself.
public sealed record GpuApp(string Name, string WingetId, string Url);

public static class GpuApps
{
    public static GpuApp? For(DeviceDriver d)
    {
        if (!string.Equals(d.Class, "DISPLAY", StringComparison.OrdinalIgnoreCase)) return null;
        var t = (d.Maker + " " + d.Name).ToLowerInvariant();
        if (t.Contains("nvidia")) return new("NVIDIA App", "", "https://www.nvidia.com/en-us/software/nvidia-app/");   // not in winget: the official page opens
        if (t.Contains("amd") || t.Contains("radeon") || t.Contains("advanced micro")) return new("AMD Software: Adrenalin Edition", "", "https://www.amd.com/en/support/download/drivers.html");
        if (t.Contains("intel")) return new("Intel Driver & Support Assistant", "Intel.IntelDriverAndSupportAssistant", "https://www.intel.com/content/www/us/en/support/detect.html");
        return null;
    }

    // Returns (true, "") when the official installer was downloaded and started. (false, reason) means: open the official page instead.
    public static async Task<(bool Ok, string Msg)> InstallAsync(GpuApp a, CancellationToken ct)
    {
        if (!StoreEdition.Allows(StoreFeature.DriverInstall)) return (false, StoreEdition.Explain(StoreFeature.DriverInstall));
        if (a.WingetId.Length == 0) return (false, "This maker has no automatic installer. The official page opens instead.");
        try
        {
            var psi = new ProcessStartInfo("winget.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var x in new[] { "install", "--id", a.WingetId, "-e", "--source", "winget", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" }) psi.ArgumentList.Add(x);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException();
            _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromMinutes(20));
            try { await p.WaitForExitAsync(to.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; return (false, "The download took too long."); }
            if (p.ExitCode == 0 || p.ExitCode == -1978335189) { TryStart(a); return (true, ""); }   // -1978335189 = already installed
            return (false, "The automatic download did not work (code " + p.ExitCode + ").");
        }
        catch (System.ComponentModel.Win32Exception) { return (false, "winget is not available on this PC."); }
    }

    // opens the freshly installed app so the user can do the one-time setup
    static void TryStart(GpuApp a)
    {
        try
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string[] c = a.Name.StartsWith("NVIDIA", StringComparison.Ordinal)
                ? new[] { Path.Combine(pf, "NVIDIA Corporation", "NVIDIA app", "CEF", "NVIDIA app.exe"), Path.Combine(pf, "NVIDIA Corporation", "NVIDIA App", "CEF", "NVIDIA App.exe") }
                : new[] { Path.Combine(pf86, "Intel", "Driver and Support Assistant", "DSATray.exe"), Path.Combine(pf, "Intel", "Driver and Support Assistant", "DSATray.exe") };
            var f = c.FirstOrDefault(File.Exists);
            if (f != null) Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
        }
        catch { }
    }
}
