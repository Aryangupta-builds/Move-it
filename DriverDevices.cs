using System.Diagnostics;
using System.Text.Json;

namespace MoveIt;

// "Your devices": lists the graphics card, keyboard, mouse, sound, network and other parts with their driver version, and says where the
// newer driver really comes from. A GPU driver (NVIDIA, AMD, Intel) comes from the GPU maker, not from Windows Update.
// MOVE IT only reads the list and opens the official page. It never downloads or installs a driver from here.
public sealed record DeviceDriver(string Name, string Maker, string Version, string Date, string Class);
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

    public static Task<List<DeviceDriver>> ReadAsync(CancellationToken ct) => Task.Run(() =>
    {
        try { var cs = Items(Ps("Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer,Model | ConvertTo-Json -Compress")).FirstOrDefault(); if (cs.ValueKind == JsonValueKind.Object) Pc = (S(cs, "Manufacturer") + " " + S(cs, "Model")).Trim(); } catch { }
        var res = new List<DeviceDriver>();
        var json = Ps("Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceName -and ($_.DeviceClass -in 'DISPLAY','KEYBOARD','MOUSE','MEDIA','NET','BLUETOOTH','HIDCLASS','CAMERA','IMAGE','SYSTEM') } | Select-Object DeviceName,Manufacturer,DriverVersion,@{n='D';e={if($_.DriverDate){$_.DriverDate.ToString('yyyy-MM-dd')}else{''}}},DeviceClass | ConvertTo-Json -Compress");
        ct.ThrowIfCancellationRequested();
        foreach (var e in Items(json))
            res.Add(new DeviceDriver(S(e, "DeviceName"), S(e, "Manufacturer"), S(e, "DriverVersion"), S(e, "D"), S(e, "DeviceClass")));
        // one row per device name; graphics card first, then keyboard / mouse, then the rest. Microsoft's own generic parts (hubs, virtual adapters) are hidden.
        string[] order = { "DISPLAY", "KEYBOARD", "MOUSE", "HIDCLASS", "MEDIA", "NET", "BLUETOOTH", "CAMERA", "IMAGE", "SYSTEM" };
        return res.Where(x => !x.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && !x.Name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) && !x.Name.Contains("Generic", StringComparison.OrdinalIgnoreCase))
                  .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                  .OrderBy(x => { var i = Array.IndexOf(order, x.Class.ToUpperInvariant()); return i < 0 ? 99 : i; }).ThenBy(x => x.Name).Take(40).ToList();
    }, ct);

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
