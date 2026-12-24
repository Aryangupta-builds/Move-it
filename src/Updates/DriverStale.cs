using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MoveIt;

// "Clean old driver copies". Every time a driver is updated, Windows keeps the older copy in the driver store (C:\Windows\System32\DriverStore).
// This page finds the copies that a NEWER copy of the SAME driver has replaced, shows their size, and removes the ones the person ticks.
// The safety rules:
//   - two packages are "the same driver" only when the original INF name AND the maker both match (an INF name alone is not unique);
//   - a copy counts as old only when a newer copy of the same driver is bound to real hardware. A copy that is merely unused is NOT old:
//     virtual adapters (VPN, Tailscale, WireGuard) and unplugged devices (printer, dock, phone) look unused while idle;
//   - versions are compared only when both are plain dotted numbers;
//   - if the list of drivers in use cannot be read, nothing is offered;
//   - the in-use check is made again at the moment of removal, in the administrator script, and pnputil is never run with /force.
public sealed record RawDriver(string Published, string Original, string Provider, string Class, string Version, string Date, string Signer);
public sealed record StalePackage(string Published, string Original, string Provider, string Class, string Version, string Date, long Size, bool Stale);
public sealed record StaleScan(List<StalePackage> All, bool ListFailed)
{
    public List<StalePackage> Stale => All.Where(x => x.Stale).ToList();
    public long StaleSize => Stale.Sum(x => x.Size);
}
public sealed record StaleResult(bool Ok, int Removed, int Failed, long Freed, string Error, List<string> Lines);

public static class DriverStale
{
    static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
    static readonly Regex OemName = new(@"^oem\d+\.inf$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // ---------- pure logic (also checked by the self-test) ----------

    public static List<RawDriver> ParseEnum(string text)
    {
        var res = new List<RawDriver>();
        foreach (var block in Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n"))
        {
            var f = new Dictionary<string, string>(); var vals = new List<string>();
            foreach (var line in block.Trim().Split('\n'))
            {
                var m = Regex.Match(line, @"^\s*(.+?)\s*[:：]\s+(.+)$");   // ':' or the full-width colon of Chinese / Japanese Windows
                if (m.Success) { f[m.Groups[1].Value.Trim().ToLowerInvariant()] = m.Groups[2].Value.Trim(); vals.Add(m.Groups[2].Value.Trim()); }
            }
            if (!f.ContainsKey("published name") && !f.ContainsKey("oem inf")) LocalizedFields(vals, f);   // field names are translated: read the fields by what they contain
            string G(params string[] keys) { foreach (var k in keys) if (f.TryGetValue(k, out var v) && v.Length > 0) return v; return ""; }
            var pub = G("published name", "oem inf");
            if (pub.Length == 0 || !pub.StartsWith("oem", StringComparison.OrdinalIgnoreCase)) continue;
            var ver = G("driver version", "version"); var date = G("driver date", "date");
            var dv = G("driver date and version");   // Windows 11 24H2 and later: "07/18/1968 10.1.45.9"
            if (dv.Length > 0 && (ver.Length == 0 || date.Length == 0))
            {
                var m = Regex.Match(dv, @"^(\S+)\s+(\S+)$");
                if (m.Success) { if (date.Length == 0) date = m.Groups[1].Value; if (ver.Length == 0) ver = m.Groups[2].Value; }
            }
            var dm = Regex.Match(ver, @"^(\d{1,4}[/.\-]\d{1,2}[/.\-]\d{1,4})\s+(\d+(?:\.\d+)*)$");   // pnputil prints "Driver Version: 06/21/2006 10.0.19041.1": date, then version
            if (dm.Success) { if (date.Length == 0) date = dm.Groups[1].Value; ver = dm.Groups[2].Value; }
            var orig = G("original name", "original inf"); if (orig.Length == 0) orig = pub;
            var prov = G("driver package provider", "provider name", "provider"); if (prov.Length == 0) prov = "Unknown";
            var cls = G("class name", "class", "device class"); if (cls.Length == 0) cls = "Unknown";
            res.Add(new RawDriver(pub, orig, prov, cls, ver, date, G("signer name", "signer")));
        }
        return res;
    }

    // pnputil translates the names in front of the values ("Published Name" is "Veröffentlichter Name" in German), but the ORDER of the fields and the
    // shape of the values are the same everywhere: oemNN.inf, original INF, provider, class, class GUID, version (with or without date), signer.
    // Fills the English names that ParseEnum looks for, so one code path reads every language.
    static void LocalizedFields(List<string> v, Dictionary<string, string> f)
    {
        int pub = v.FindIndex(x => OemName.IsMatch(x));
        if (pub < 0) return;
        f["published name"] = v[pub];
        if (pub + 1 < v.Count && v[pub + 1].EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) f["original name"] = v[pub + 1];
        int guid = v.FindIndex(pub + 1, x => Regex.IsMatch(x, @"^\{?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}?$"));
        if (guid < 0) return;
        if (guid - 1 > pub) f["class name"] = v[guid - 1];
        if (guid - 2 > pub + 1) f["driver package provider"] = v[guid - 2];
        if (guid + 1 < v.Count) f["driver version"] = v[guid + 1];
        if (guid + 2 < v.Count) f["signer name"] = v[guid + 2];
    }

    public static bool Comparable(string v) => Regex.IsMatch(v.Trim(), @"^\d+(\.\d+)*$");

    public static int Compare(string a, string b)
    {
        int[] P(string s) => s.Split('.').Select(n => int.TryParse(n, out var x) ? x : 0).ToArray();
        var pa = P(a); var pb = P(b);
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int na = i < pa.Length ? pa[i] : 0, nb = i < pb.Length ? pb[i] : 0;
            if (na != nb) return na.CompareTo(nb);
        }
        return 0;
    }

    public static string IdentityKey(RawDriver d)
    {
        var pub = d.Published.Trim().ToLowerInvariant(); var orig = d.Original.Trim().ToLowerInvariant(); var prov = d.Provider.Trim().ToLowerInvariant();
        bool hasOrig = orig.EndsWith(".inf") && orig != pub, hasProv = prov.Length > 0 && prov != "unknown";
        return hasOrig && hasProv ? "inf:" + orig + "|" + prov : "pkg:" + pub;
    }

    // names (lowercase, like "oem7.inf") of the copies that a newer, hardware-bound copy of the same driver has replaced
    public static HashSet<string> FindSuperseded(List<RawDriver> all, HashSet<string> active)
    {
        var res = new HashSet<string>();
        foreach (var g in all.GroupBy(IdentityKey))
        {
            var group = g.ToList(); if (group.Count < 2) continue;
            RawDriver? anchor = null;
            foreach (var d in group)
            {
                if (!active.Contains(d.Published.ToLowerInvariant()) || !Comparable(d.Version)) continue;
                if (anchor == null || Compare(d.Version, anchor.Version) > 0) anchor = d;
            }
            if (anchor == null) continue;
            foreach (var d in group)
            {
                if (active.Contains(d.Published.ToLowerInvariant()) || !Comparable(d.Version)) continue;
                if (Compare(anchor.Version, d.Version) > 0) res.Add(d.Published.ToLowerInvariant());
            }
        }
        return res;
    }

    // ---------- reading this PC ----------

    static async Task<string> Run(string exe, IEnumerable<string> args, CancellationToken ct, int seconds = 30)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe + " could not be started.");
        var o = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct); to.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { await p.WaitForExitAsync(to.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } if (ct.IsCancellationRequested) throw; throw new TimeoutException(exe + " did not answer in time."); }
        return await o;
    }

    // names of the driver packages that real devices use right now ("oem7.inf"); empty set when this cannot be read
    public static async Task<HashSet<string>> ActiveAsync(CancellationToken ct)
    {
        var res = new HashSet<string>();
        try
        {
            var txt = await Run("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                Encode("Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.InfName -like 'oem*.inf' } | Select-Object -ExpandProperty InfName | Sort-Object -Unique") }, ct, 60);
            foreach (var l in txt.Split('\n')) { var n = l.Trim().ToLowerInvariant(); if (n.Length > 0) res.Add(n); }
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            // No "/connected": that leaves out unplugged devices (printer, dock, phone), and their drivers would then look unused and be offered for removal.
            // The label before the name is translated on a non-English Windows, so only the oemNN.inf name itself is matched.
            try { var txt = await Run("pnputil.exe", new[] { "/enum-devices" }, ct, 60); foreach (Match m in Regex.Matches(txt, @"\b(oem\d+\.inf)\b", RegexOptions.IgnoreCase)) res.Add(m.Groups[1].Value.ToLowerInvariant()); }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return res;
    }

    // oem7.inf -> folder(s) in the driver store, read from the DriverDatabase registry key (the same place Windows uses)
    static Dictionary<string, string> FolderMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\DriverDatabase\DriverInfFiles");
            if (k == null) return map;
            foreach (var name in k.GetSubKeyNames())
            {
                if (!OemName.IsMatch(name)) continue;
                using var sk = k.OpenSubKey(name);
                var v = sk?.GetValue("");
                var first = v is string[] arr ? arr.FirstOrDefault() : v as string;
                if (!string.IsNullOrWhiteSpace(first)) map[name] = first.Trim();
            }
        }
        catch { }
        return map;
    }

    static long DirSize(string dir)
    {
        long t = 0;
        try { foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) { try { t += f.Length; } catch { } } } catch { }
        return t;
    }

    static string StoreRoot => Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "System32", "DriverStore", "FileRepository");

    public static Task<StaleScan> ScanAsync(CancellationToken ct) => Task.Run(async () =>
    {
        string txt;
        try { txt = await Run("pnputil.exe", new[] { "/enum-drivers" }, ct); }
        catch (OperationCanceledException) { throw; }
        catch { txt = await Run("pnputil.exe", new[] { "-e" }, ct); }
        var raw = ParseEnum(txt);
        if (raw.Count == 0) return new StaleScan(new(), true);
        var active = await ActiveAsync(ct);
        var map = FolderMap();
        var old = active.Count == 0 ? new HashSet<string>() : FindSuperseded(raw, active);   // nothing known to be in use = nothing is offered
        var list = new List<StalePackage>();
        foreach (var d in raw)
        {
            ct.ThrowIfCancellationRequested();
            long size = map.TryGetValue(d.Published, out var folder) ? DirSize(Path.Combine(StoreRoot, folder)) : 0;
            list.Add(new StalePackage(d.Published, d.Original, d.Provider, d.Class, d.Version, d.Date, size, old.Contains(d.Published.ToLowerInvariant())));
        }
        return new StaleScan(list, active.Count == 0);
    }, ct);

    // Removes the chosen copies with administrator rights (one Windows question). The in-use check is made again inside the script.
    public static async Task<StaleResult> CleanAsync(IEnumerable<string> names, bool restorePoint, CancellationToken ct)
    {
        var good = names.Where(n => OemName.IsMatch(n)).Select(n => n.ToLowerInvariant()).Distinct().ToList();   // only oemNN.inf ever reaches the script
        if (good.Count == 0) return new(false, 0, 0, 0, "Nothing to remove.", new());
        var sizes = FolderMap().ToDictionary(kv => kv.Key.ToLowerInvariant(), kv => DirSize(Path.Combine(StoreRoot, kv.Value)));
        string dir = Path.Combine(Path.GetTempPath(), "MoveIt-drvstore-" + System.Guid.NewGuid().ToString("N"));   // only the RESULT is read from here; no script is ever run from it
        Directory.CreateDirectory(dir);
        string outFile = Path.Combine(dir, "result.json");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("$out=" + ElevatedPs.Q(outFile));
        sb.AppendLine("try {");
        sb.AppendLine("$names=@(" + string.Join(",", good.Select(g => "'" + g + "'")) + ")");
        if (restorePoint) sb.AppendLine("try { Enable-ComputerRestore -Drive \"$env:SystemDrive\\\"; Checkpoint-Computer -Description 'Move It: before driver cleanup' -RestorePointType MODIFY_SETTINGS } catch {}");
        sb.AppendLine(@"
$act=@{}
Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.InfName -like 'oem*.inf' } | ForEach-Object { $act[$_.InfName.ToLower()]=$true }
$items=@()
foreach($n in $names){
  if($act.ContainsKey($n)){ $items+=[pscustomobject]@{ Name=$n; Ok=$false; Msg='In use by a device now' }; continue }
  $o=(& pnputil.exe /delete-driver $n 2>&1 | Out-String).Trim()
  $ok=($LASTEXITCODE -eq 0)
  $items+=[pscustomobject]@{ Name=$n; Ok=$ok; Msg=$o }
}
[pscustomobject]@{ Ok=$true; Items=$items } | ConvertTo-Json -Depth 4 -Compress | Set-Content -Path $out -Encoding UTF8
} catch { [pscustomobject]@{ Ok=$false; Error=[string]$_.Exception.Message } | ConvertTo-Json -Compress | Set-Content -Path $out -Encoding UTF8 }");
        try
        {
            Process? p;
            try { p = AdminGate.Start(AdminOp.DriverCleanup, sb.ToString()); }
            catch (System.ComponentModel.Win32Exception w) when (w.NativeErrorCode == 1223) { return new(false, 0, 0, 0, "You did not allow Move It to make changes (Windows question was cancelled).", new()); }
            if (p == null) return new(false, 0, 0, 0, "The cleaner could not be started.", new());
            using (p) { try { await p.WaitForExitAsync(ct); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; } }
            if (!File.Exists(outFile)) return new(false, 0, 0, 0, "Windows did not report a result.", new());
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(outFile, ct));
            var root = doc.RootElement;
            if (!(root.TryGetProperty("Ok", out var ok) && ok.GetBoolean())) return new(false, 0, 0, 0, root.TryGetProperty("Error", out var er) ? er.GetString() ?? "Unknown error" : "Unknown error", new());
            int removed = 0, failed = 0; long freed = 0; var lines = new List<string>();
            JsonElement items = root.GetProperty("Items");
            IEnumerable<JsonElement> seq = items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : new[] { items };
            foreach (var it in seq)
            {
                string n = it.GetProperty("Name").GetString() ?? ""; bool done = it.GetProperty("Ok").GetBoolean(); string msg = it.TryGetProperty("Msg", out var m) ? m.GetString() ?? "" : "";
                if (done) { removed++; if (sizes.TryGetValue(n, out var sz)) freed += sz; lines.Add("Removed " + n); }
                else { failed++; lines.Add(n + ": " + (msg.Length > 140 ? msg[..140] : msg)); }
            }
            return new(true, removed, failed, freed, "", lines);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
