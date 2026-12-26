using System.Text;
using System.Text.Json;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace MoveIt;

// "Bluetooth devices" for a laptop-to-laptop migration. Store-safe: only the public Windows.Devices.Enumeration / Windows.Devices.Bluetooth
// WinRT APIs are used, no administrator rights, no extra manifest capability (the app already runs full trust), nothing is changed on either PC.
//
// OLD laptop (read only): StageAsync() lists every PAIRED Bluetooth Classic and Bluetooth LE device (name, address, kind, category, maker hint, device id)
//   and writes ONE small file, BluetoothDevices\bluetooth-devices.json, into a temporary folder that is sent through the normal verified transfer.
//   Pairing secrets (the link keys Windows stores for each device) are NEVER read, exported or copied: they are not needed and must not leave the PC.
//   A device cannot be paired remotely anyway, so the list is only a checklist for the new laptop.
//
// NEW laptop: Read() + CheckAsync() turn the list into rows (Ready to pair / Already paired / Skipped). "Pair now" opens the Windows Bluetooth page
//   (ms-settings:bluetooth); Watch() raises Changed while the person pairs, so the assistant ticks devices off live. Skipped devices are remembered locally.
// Written, NOT compiled, NOT tested.
public static class BluetoothMigration
{
    public const string Folder = "BluetoothDevices";            // DestPrefix on the new laptop, under the save folder
    public const string FileName = "bluetooth-devices.json";
    public const string SettingsUri = "ms-settings:bluetooth";
    const string StageParent = "MoveIt-Bluetooth";
    const int MaxDevices = 200;                                  // a sane cap for a file that arrives from another PC

    public sealed class Device
    {
        public string Name { get; set; } = "";
        public string Address { get; set; } = "";                 // AA:BB:CC:DD:EE:FF, "" when Windows did not report one
        public string Kind { get; set; } = "Classic";             // "Classic" or "LE"
        public string Category { get; set; } = "Other";           // Audio, Keyboard, Mouse, Controller, Phone, Computer, Wearable, Other
        public string Vendor { get; set; } = "";                  // maker hint, "" when unknown
        public string DeviceId { get; set; } = "";                // Windows device id on the OLD laptop (metadata only, never used to pair)
    }

    public sealed class Manifest
    {
        public int Version { get; set; } = 1;
        public string FromDevice { get; set; } = "";
        public List<Device> Devices { get; set; } = new();
    }

    public enum RePairState { ReadyToPair, AlreadyPaired, Skipped }
    public sealed record Row(Device Device, RePairState State);

    static string LocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "Bluetooth");
    static string SkipPath => Path.Combine(LocalFolder, "repair-skipped.json");

    static readonly string[] Props =
    {
        "System.Devices.Aep.DeviceAddress", "System.Devices.Aep.IsPaired", "System.Devices.Aep.Manufacturer",
        "System.Devices.Aep.Bluetooth.Cod.Major", "System.Devices.Aep.Bluetooth.Cod.Minor",
    };

    // ---------------------------------------------------------------- reading what is paired (both laptops)
    // Never throws: a missing radio, Bluetooth switched off or a policy block gives an empty list and a plain-language note.
    public static async Task<(List<Device> devices, string note)> ReadPairedAsync(CancellationToken ct)
    {
        var all = new List<Device>(); string note = "";
        foreach (var (selector, kind) in new[]
        {
            (BluetoothDevice.GetDeviceSelectorFromPairingState(true), "Classic"),
            (BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), "LE"),
        })
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var found = await DeviceInformation.FindAllAsync(selector, Props, DeviceInformationKind.AssociationEndpoint).AsTask(ct);
                foreach (var di in found)
                {
                    var d = FromInfo(di, kind);
                    if (d.Name.Length == 0 && d.Address.Length == 0) continue;
                    // the same headphones can show up as Classic and LE: keep one row per address
                    if (d.Address.Length > 0 && all.Any(x => x.Address == d.Address)) continue;
                    all.Add(d);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { note = "Windows did not give the Bluetooth list. Is Bluetooth turned on and allowed on this laptop?"; }
        }
        return (all.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxDevices).ToList(), note);
    }

    static Device FromInfo(DeviceInformation di, string kind)
    {
        string P(string k) { try { return di.Properties.TryGetValue(k, out var v) && v != null ? v.ToString() ?? "" : ""; } catch { return ""; } }
        int N(string k) { try { return di.Properties.TryGetValue(k, out var v) && v != null ? Convert.ToInt32(v) : -1; } catch { return -1; } }
        var name = Clean(di.Name, 80);
        var addr = NormalizeAddress(P("System.Devices.Aep.DeviceAddress"));
        return new Device
        {
            Name = name, Address = addr, Kind = kind, Vendor = Clean(P("System.Devices.Aep.Manufacturer"), 60), DeviceId = Clean(di.Id, 200),
            Category = Categorize(N("System.Devices.Aep.Bluetooth.Cod.Major"), N("System.Devices.Aep.Bluetooth.Cod.Minor"), name),
        };
    }

    static string Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder();
        foreach (var ch in s.Trim()) { if (!char.IsControl(ch)) sb.Append(ch); if (sb.Length >= max) break; }
        return sb.ToString();
    }

    public static string NormalizeAddress(string raw)
    {
        var hex = new string((raw ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return "";
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    // Bluetooth "class of device": major 1 computer, 2 phone, 4 audio/video, 5 peripheral, 7 wearable. LE devices have no class, so the name is the hint.
    public static string Categorize(int major, int minor, string name)
    {
        switch (major)
        {
            case 1: return "Computer";
            case 2: return "Phone";
            case 4: return "Audio";
            case 5:
                int pointing = minor >= 0 ? (minor >> 4) & 3 : 0, low = minor >= 0 ? minor & 0xF : 0;
                if (low is 1 or 2) return "Controller";
                return pointing switch { 1 => "Keyboard", 2 => "Mouse", 3 => "Keyboard", _ => FromName(name) };
            case 7: return "Wearable";
        }
        return FromName(name);
    }

    static string FromName(string n)
    {
        bool Has(params string[] w) => w.Any(x => n.Contains(x, StringComparison.OrdinalIgnoreCase));
        if (Has("keyboard", "keychron")) return "Keyboard";
        if (Has("mouse", "mx master", "trackpad")) return "Mouse";
        if (Has("controller", "gamepad", "joy-con", "dualsense", "dualshock", "xbox")) return "Controller";
        if (Has("headphone", "headset", "earbud", "buds", "airpods", "speaker", "soundbar", "jbl", "bose", "wh-1000", "wf-1000")) return "Audio";
        if (Has("watch", "band", "fit")) return "Wearable";
        if (Has("iphone", "pixel", "galaxy", "phone")) return "Phone";
        return "Other";
    }

    // ---------------------------------------------------------------- OLD laptop
    // Writes the package into a fresh folder under %TEMP% (the "free up the old laptop" step never deletes it) and returns it for the normal pipeline.
    // Returns null when nothing is paired or Bluetooth cannot be read. Read only: nothing on this laptop is changed.
    public static async Task<(ScanRoot? root, string note)> StageAsync(string deviceName, CancellationToken ct)
    {
        try
        {
            var (devices, note) = await ReadPairedAsync(ct);
            if (devices.Count == 0) return (null, note.Length > 0 ? note : "No paired Bluetooth devices were found.");
            var parent = Path.Combine(Path.GetTempPath(), StageParent);
            try { if (Directory.Exists(parent)) Directory.Delete(parent, true); } catch { }   // a package of an earlier run
            var dir = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var m = new Manifest { FromDevice = deviceName, Devices = devices };
            await File.WriteAllTextAsync(Path.Combine(dir, FileName), JsonSerializer.Serialize(m, AppJsonIndented.Default.BluetoothManifest), new UTF8Encoding(false), ct);
            return (new ScanRoot { Category = "Bluetooth", Name = "Bluetooth devices (list only)", Path = dir, DestPrefix = Folder }, "");
        }
        catch (OperationCanceledException) { throw; }
        catch { return (null, "The Bluetooth device list could not be prepared."); }
    }

    // quick count for the checkbox caption, no file is written
    public static async Task<int> CountAsync() { try { return (await ReadPairedAsync(CancellationToken.None)).devices.Count; } catch { return 0; } }

    // ---------------------------------------------------------------- NEW laptop
    public static string? FindManifest(string saveFolder)
    {
        try { var p = Path.Combine(saveFolder, Folder, FileName); return File.Exists(p) ? p : null; } catch { return null; }
    }

    public static Manifest? Read(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > 1024 * 1024) return null;                    // the file comes from another PC: bounded and sanitised
            var m = JsonSerializer.Deserialize(File.ReadAllText(path), AppJson.Default.BluetoothManifest);
            if (m == null || m.Version != 1) return null;
            m.FromDevice = Clean(m.FromDevice, 80);
            m.Devices = m.Devices.Take(MaxDevices).Select(d => new Device
            {
                Name = Clean(d.Name, 80), Address = NormalizeAddress(d.Address), Kind = d.Kind == "LE" ? "LE" : "Classic",
                Category = Clean(d.Category, 20).Length == 0 ? "Other" : Clean(d.Category, 20), Vendor = Clean(d.Vendor, 60), DeviceId = Clean(d.DeviceId, 200),
            }).Where(d => d.Name.Length > 0 || d.Address.Length > 0).ToList();
            return m;
        }
        catch { return null; }
    }

    static string KeyOf(Device d) => d.Address.Length > 0 ? d.Address : d.Kind + "|" + d.Name.ToLowerInvariant();

    static HashSet<string> LoadSkipped()
    {
        try { return File.Exists(SkipPath) ? new HashSet<string>(JsonSerializer.Deserialize(File.ReadAllText(SkipPath), AppJson.Default.ListString) ?? new(), StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase); }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    public static void SetSkipped(Device d, bool skipped)
    {
        try
        {
            var s = LoadSkipped(); if (skipped) s.Add(KeyOf(d)); else s.Remove(KeyOf(d));
            Directory.CreateDirectory(LocalFolder);
            File.WriteAllText(SkipPath, JsonSerializer.Serialize(s.ToList(), AppJson.Default.ListString), new UTF8Encoding(false));
        }
        catch { }
    }

    // Compares the list with what this laptop has paired right now. A device already paired here (same address, or same name when no address) is ticked.
    public static async Task<(List<Row> rows, string note)> CheckAsync(Manifest m, CancellationToken ct)
    {
        var (here, note) = await ReadPairedAsync(ct);
        var paired = new HashSet<string>(here.Select(KeyOf), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(here.Select(h => h.Name.ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
        var skipped = LoadSkipped();
        var rows = m.Devices.Select(d =>
            new Row(d, paired.Contains(KeyOf(d)) || (d.Address.Length == 0 && names.Contains(d.Name.ToLowerInvariant())) ? RePairState.AlreadyPaired
                     : skipped.Contains(KeyOf(d)) ? RePairState.Skipped : RePairState.ReadyToPair)).ToList();
        return (rows, note);
    }

    // "Pair now": Windows' own Bluetooth page does the pairing (the person puts the device in pairing mode and picks it). Nothing is paired silently.
    public static async Task<bool> OpenSettingsAsync()
    {
        try { return await Windows.System.Launcher.LaunchUriAsync(new Uri(SettingsUri)); } catch { return false; }
    }

    // Raises Changed (on a background thread, at most once per second) whenever a paired Bluetooth device appears or changes. Dispose to stop.
    public static IDisposable Watch(Action changed)
    {
        var w = new Watcher(changed); w.Start(); return w;
    }

    sealed class Watcher : IDisposable
    {
        readonly Action changed; readonly List<DeviceWatcher> watchers = new(); readonly object gate = new(); Timer? debounce; bool disposed;
        public Watcher(Action changed) { this.changed = changed; }
        public void Start()
        {
            foreach (var selector in new[] { BluetoothDevice.GetDeviceSelectorFromPairingState(true), BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
            {
                try
                {
                    var w = DeviceInformation.CreateWatcher(selector, Props, DeviceInformationKind.AssociationEndpoint);
                    w.Added += (_, _) => Poke(); w.Updated += (_, _) => Poke(); w.Removed += (_, _) => Poke();
                    w.Start(); watchers.Add(w);
                }
                catch { }
            }
        }
        void Poke()
        {
            lock (gate)
            {
                if (disposed) return;
                debounce?.Dispose();
                debounce = new Timer(_ => { try { if (!disposed) changed(); } catch { } }, null, 1000, Timeout.Infinite);
            }
        }
        public void Dispose()
        {
            lock (gate) { disposed = true; debounce?.Dispose(); }
            foreach (var w in watchers) { try { if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop(); } catch { } }
        }
    }

    public static string Glyph(string category) => category switch
    {
        "Audio" => "\uE7F5", "Keyboard" => "\uE765", "Mouse" => "\uE962", "Controller" => "\uE7FC", "Phone" => "\uE8EA",
        "Computer" => "\uE7F8", "Wearable" => "\uE916", _ => "\uE702",
    };
}
