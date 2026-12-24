using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MoveIt;

// Phase 6 (Store edition): the hardware and driver inventory WITHOUT PowerShell or WMI.
// It reads the Windows device list with SetupAPI (setupapi.dll), the same source Device Manager uses. Read only: nothing is installed, changed or removed.
// A packaged (MSIX, full trust) app may call SetupAPI for reading; it needs no administrator permission and no extra capability.
// The direct build keeps its PowerShell reader (DriverDevices.ReadPowerShell); this reader is used where the edition must not start PowerShell.
public sealed record HardwareDevice(string InstanceId, string Name, string Maker, string Class, string DriverVersion, string DriverDate, string DriverProvider, string[] HardwareIds, uint ProblemCode);

public static class DriverInventory
{
    // device property keys (devpkey.h)
    static readonly Guid GDevice = new("a45c254e-df1c-4efd-8020-67d146a850e0");   // DEVPKEY_Device_*
    static readonly Guid GDriver = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");   // DEVPKEY_Device_Driver*
    static readonly Guid GStatus = new("4340a6c5-93fa-4706-972c-7b648008a5a7");   // DEVPKEY_Device_ProblemCode
    const uint PidDesc = 2, PidHardwareIds = 3, PidClass = 9, PidMaker = 13, PidFriendly = 14;
    const uint PidDriverDate = 2, PidDriverVersion = 3, PidDriverProvider = 9;
    const uint PidProblem = 3;
    const int DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4;
    static readonly IntPtr Invalid = new(-1);

    [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder? id, int size, out int required);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type, byte[]? buffer, int size, out int required, int flags);

    static byte[]? Raw(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid)
    {
        var key = new DEVPROPKEY { fmtid = g, pid = pid };
        SetupDiGetDevicePropertyW(set, ref d, ref key, out _, null, 0, out int need, 0);   // size probe: fails with "buffer too small" when the property exists, "not found" when it does not
        if (need <= 0 || need > 64 * 1024) return null;
        var buf = new byte[need];
        return SetupDiGetDevicePropertyW(set, ref d, ref key, out _, buf, buf.Length, out _, 0) ? buf : null;
    }
    static string Str(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid) { var b = Raw(set, ref d, g, pid); return b == null ? "" : Encoding.Unicode.GetString(b).TrimEnd('\0').Trim(); }
    static string[] List(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid) { var b = Raw(set, ref d, g, pid); return b == null ? Array.Empty<string>() : DriverFacts.SplitMulti(Encoding.Unicode.GetString(b)); }
    static uint U32(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid) { var b = Raw(set, ref d, g, pid); return b != null && b.Length >= 4 ? BitConverter.ToUInt32(b, 0) : 0; }
    static string FileTimeDate(IntPtr set, ref SP_DEVINFO_DATA d, Guid g, uint pid) { var b = Raw(set, ref d, g, pid); return b != null && b.Length >= 8 ? DriverFacts.FromFileTime(BitConverter.ToInt64(b, 0)) : ""; }

    /// Every device that is present now, with name, maker, driver version / date / provider, hardware ids and the Device Manager problem code. Throws when the device list cannot be opened.
    public static List<HardwareDevice> Read(CancellationToken ct)
    {
        var res = new List<HardwareDevice>();
        var set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == Invalid || set == IntPtr.Zero) throw new InvalidOperationException("Windows did not give the list of devices.");
        try
        {
            for (int i = 0; ; i++)
            {
                ct.ThrowIfCancellationRequested();
                var d = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiEnumDeviceInfo(set, i, ref d)) break;   // no more devices
                string name = Str(set, ref d, GDevice, PidFriendly); if (name.Length == 0) name = Str(set, ref d, GDevice, PidDesc);
                if (name.Length == 0) continue;
                string prov = Str(set, ref d, GDriver, PidDriverProvider), maker = Str(set, ref d, GDevice, PidMaker); if (maker.Length == 0) maker = prov;
                var idb = new StringBuilder(256); SetupDiGetDeviceInstanceIdW(set, ref d, idb, idb.Capacity, out _);
                res.Add(new HardwareDevice(idb.ToString(), name, maker, Str(set, ref d, GDevice, PidClass), Str(set, ref d, GDriver, PidDriverVersion),
                    FileTimeDate(set, ref d, GDriver, PidDriverDate), prov, List(set, ref d, GDevice, PidHardwareIds), U32(set, ref d, GStatus, PidProblem)));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return res;
    }

    /// "HP HP 650 Notebook PC": the PC maker and model from the firmware data Windows keeps in the registry (read only; no WMI, no PowerShell)
    public static string PcName()
    {
        try
        {
            const string k = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
            return ((Registry.GetValue(k, "SystemManufacturer", null) as string ?? "") + " " + (Registry.GetValue(k, "SystemProductName", null) as string ?? "")).Trim();
        }
        catch { return ""; }
    }
}

// Pure helpers (no Windows calls), checked by MoveIt.exe --selftest.
public static class DriverFacts
{
    // device classes the driver page lists (same list as the PowerShell reader)
    public static readonly HashSet<string> ShownClasses = new(StringComparer.OrdinalIgnoreCase)
    { "DISPLAY", "KEYBOARD", "MOUSE", "MEDIA", "NET", "BLUETOOTH", "HIDCLASS", "CAMERA", "IMAGE", "SYSTEM" };

    /// a Windows multi-string (items split by a zero character, ends with two) -> its items
    public static string[] SplitMulti(string s) => s.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// FILETIME ticks (UTC, 100 ns since 1601) -> "yyyy-MM-dd"; empty for a missing or impossible date
    public static string FromFileTime(long ft)
    {
        if (ft <= 0) return "";
        try { var t = DateTime.FromFileTimeUtc(ft); return t.Year < 1990 || t.Year > 2100 ? "" : t.ToString("yyyy-MM-dd"); } catch { return ""; }
    }

    /// null = cannot compare (a version that is not plain numbers is never called older or newer); otherwise the sign of a - b
    public static int? CompareVersions(string a, string b)
    {
        a = a.Trim(); b = b.Trim();
        if (!DriverStale.Comparable(a) || !DriverStale.Comparable(b)) return null;
        return Math.Sign(DriverStale.Compare(a, b));
    }

    /// does a Windows Update driver (one hardware id) belong to this device (any of its hardware / compatible ids)?
    public static bool HardwareMatches(string[] deviceIds, string updateHardwareId) =>
        updateHardwareId.Trim().Length > 0 && deviceIds.Any(x => string.Equals(x.Trim(), updateHardwareId.Trim(), StringComparison.OrdinalIgnoreCase));

    /// PCI / USB vendor number inside a hardware id ("PCI\VEN_10DE&DEV_2504" -> "10DE"); empty when there is none
    public static string VendorOf(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            var m = System.Text.RegularExpressions.Regex.Match(id, @"(?:VEN|VID)_([0-9A-Fa-f]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        }
        return "";
    }

    /// plain sentence for a Device Manager problem code (0 = working). The code itself is only shown in a tooltip.
    public static string ProblemText(uint code) => code switch
    {
        0 => "Working",
        1 or 3 or 10 or 31 => "Windows could not start this device properly.",
        14 => "Restart the PC to finish setting up this device.",
        18 or 28 or 39 => "The driver is missing or damaged.",
        22 => "This device is turned off in Windows.",
        24 or 45 => "This device is not connected right now.",
        37 or 38 or 41 or 43 => "The driver stopped working or reported a problem.",
        48 => "Windows blocked this driver because of known problems.",
        52 => "Windows cannot check the driver's signature.",
        _ => "Windows reports a problem with this device."
    };
}
