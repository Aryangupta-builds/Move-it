using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Windows.Graphics.Imaging;

namespace MoveIt;

// Folder icons: 4 preset icons drawn in code (no image files), or the user's own picture / .ico.
// Windows shows a folder icon from a hidden desktop.ini + a hidden .moveit-folder.ico inside that folder. Only those two files are written.
public static class FolderIcons
{
    public const string IcoName = ".moveit-folder.ico";
    public record Preset(string Id, string Name, uint Color, int Glyph);
    public static readonly Preset[] Presets =
    {
        new("blue", "Blue", 0xFF3B82F6, 0), new("green", "Green", 0xFF22A65A, 1),
        new("orange", "Orange", 0xFFF59E0B, 2), new("sync", "Sync", 0xFF7C5CFC, 3),
    };
    public static Preset SyncPreset => Presets[3];
    public static Preset? Find(string id) => Presets.FirstOrDefault(p => p.Id == id);

    // ---- drawing (normalised 0..1 coordinates, 3x3 supersampling) ----
    static bool Round(double x, double y, double x0, double y0, double x1, double y1, double r)
    {
        if (x < x0 || x > x1 || y < y0 || y > y1) return false;
        double cx = Math.Clamp(x, x0 + r, x1 - r), cy = Math.Clamp(y, y0 + r, y1 - r);
        return (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r;
    }
    static double SegDist(double x, double y, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy), 0, 1);
        double px = ax + t * dx, py = ay + t * dy; return Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
    }
    static bool InPoly(double x, double y, (double x, double y)[] p)
    {
        bool inside = false;
        for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
            if ((p[i].y > y) != (p[j].y > y) && x < (p[j].x - p[i].x) * (y - p[i].y) / (p[j].y - p[i].y) + p[i].x) inside = !inside;
        return inside;
    }
    static bool InTri(double x, double y, (double x, double y) a, (double x, double y) b, (double x, double y) c) => InPoly(x, y, new[] { a, b, c });

    static readonly (double x, double y)[] Star = Enumerable.Range(0, 10).Select(i =>
    {
        double ang = -Math.PI / 2 + i * Math.PI / 5, rad = i % 2 == 0 ? 0.18 : 0.075;
        return (0.5 + rad * Math.Cos(ang), 0.62 + rad * Math.Sin(ang));
    }).ToArray();

    static bool Glyph(int g, double x, double y)
    {
        double cx = 0.5, cy = 0.62;
        switch (g)
        {
            case 1: return SegDist(x, y, 0.40, 0.62, 0.48, 0.71) < 0.03 || SegDist(x, y, 0.48, 0.71, 0.62, 0.53) < 0.03;
            case 2: return InPoly(x, y, Star);
            case 3:
            {
                double dx = x - cx, dy = y - cy, d = Math.Sqrt(dx * dx + dy * dy);
                if (d >= 0.105 && d <= 0.15)
                {
                    double a = Math.Atan2(dy, dx) * 180 / Math.PI; if (a < 0) a += 360;
                    if ((a >= 40 && a <= 180) || (a >= 220 && a <= 360)) return true;
                }
                foreach (var th in new[] { Math.PI, 2 * Math.PI })
                {
                    var c = (x: cx + 0.1275 * Math.Cos(th), y: cy + 0.1275 * Math.Sin(th));
                    var t = (x: -Math.Sin(th), y: Math.Cos(th)); var n = (x: Math.Cos(th), y: Math.Sin(th));
                    if (InTri(x, y, (c.x + t.x * 0.075, c.y + t.y * 0.075), (c.x + n.x * 0.06, c.y + n.y * 0.06), (c.x - n.x * 0.06, c.y - n.y * 0.06))) return true;
                }
                return false;
            }
        }
        return false;
    }

    static (double r, double g, double b, double a) Pixel(Preset p, double x, double y)
    {
        double R = ((p.Color >> 16) & 255) / 255.0, G = ((p.Color >> 8) & 255) / 255.0, B = (p.Color & 255) / 255.0;
        if (Glyph(p.Glyph, x, y) && Round(x, y, 0.06, 0.38, 0.94, 0.86, 0.06)) return (1, 1, 1, 1);
        if (Round(x, y, 0.06, 0.38, 0.94, 0.86, 0.06)) return (R, G, B, 1);                                 // front
        if (Round(x, y, 0.06, 0.26, 0.94, 0.86, 0.06) || Round(x, y, 0.08, 0.16, 0.46, 0.34, 0.04)) return (R * 0.62, G * 0.62, B * 0.62, 1);   // back + tab
        return (0, 0, 0, 0);
    }

    public static byte[] PresetPng(Preset p, int size = 256)
    {
        var rgba = new byte[size * size * 4];
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                double r = 0, g = 0, b = 0, a = 0;
                for (int sy = 0; sy < 3; sy++)
                    for (int sx = 0; sx < 3; sx++)
                    {
                        var c = Pixel(p, (px + (sx + 0.5) / 3) / size, (py + (sy + 0.5) / 3) / size);
                        r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a;
                    }
                int o = (py * size + px) * 4;
                if (a > 0) { rgba[o] = (byte)(r / a * 255); rgba[o + 1] = (byte)(g / a * 255); rgba[o + 2] = (byte)(b / a * 255); rgba[o + 3] = (byte)(a / 9 * 255); }
            }
        return Png(rgba, size, size);
    }

    // ---- PNG / ICO writers ----
    static uint[]? crcTable;
    static uint Crc(byte[] type, byte[] data)
    {
        if (crcTable == null) { var t = new uint[256]; for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[n] = c; } crcTable = t; }
        uint crc = 0xFFFFFFFFu;
        foreach (var b in type) crc = crcTable[(crc ^ b) & 255] ^ (crc >> 8);
        foreach (var b in data) crc = crcTable[(crc ^ b) & 255] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
    static void BE(Stream s, uint v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    static void Chunk(Stream s, string type, byte[] data)
    {
        var t = Encoding.ASCII.GetBytes(type);
        BE(s, (uint)data.Length); s.Write(t); s.Write(data); BE(s, Crc(t, data));
    }
    public static byte[] Png(byte[] rgba, int w, int h)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        using (var head = new MemoryStream()) { BE(head, (uint)w); BE(head, (uint)h); head.Write(new byte[] { 8, 6, 0, 0, 0 }); Chunk(ms, "IHDR", head.ToArray()); }
        var raw = new byte[h * (w * 4 + 1)];
        for (int y = 0; y < h; y++) { raw[y * (w * 4 + 1)] = 0; Buffer.BlockCopy(rgba, y * w * 4, raw, y * (w * 4 + 1) + 1, w * 4); }
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw, 0, raw.Length);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }
    public static byte[] Ico(byte[] png)
    {
        using var ms = new MemoryStream(); using var bw = new BinaryWriter(ms);
        bw.Write((short)0); bw.Write((short)1); bw.Write((short)1);
        bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0);   // 256 x 256, no palette
        bw.Write((short)1); bw.Write((short)32); bw.Write(png.Length); bw.Write(22);
        bw.Write(png); bw.Flush(); return ms.ToArray();
    }
    public static byte[] PresetIco(Preset p) => Ico(PresetPng(p));

    // a picture the user chose (png, jpg, bmp, gif, webp...) or a ready .ico
    public static async Task<byte[]> CustomIco(string path)
    {
        if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            var b = File.ReadAllBytes(path);
            if (b.Length < 22 || b.Length > 2_000_000 || b[0] != 0 || b[1] != 0 || b[2] != 1 || b[3] != 0) throw new InvalidDataException("This is not a valid .ico file.");
            return b;
        }
        var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var st = await f.OpenAsync(Windows.Storage.FileAccessMode.Read);
        var dec = await BitmapDecoder.CreateAsync(st);
        double s = 256.0 / Math.Min(dec.PixelWidth, dec.PixelHeight);
        uint sw = (uint)Math.Max(256, Math.Round(dec.PixelWidth * s)), sh = (uint)Math.Max(256, Math.Round(dec.PixelHeight * s));
        var tr = new BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant, Bounds = new BitmapBounds { X = (sw - 256) / 2, Y = (sh - 256) / 2, Width = 256, Height = 256 } };
        var pix = await dec.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, tr, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        var d = pix.DetachPixelData();
        for (int i = 0; i + 3 < d.Length; i += 4) (d[i], d[i + 2]) = (d[i + 2], d[i]);   // BGRA -> RGBA
        return Ico(Png(d, 256, 256));
    }

    // ---- apply / reset on a folder ----
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int e, uint flags, IntPtr a, IntPtr b);
    static void Notify(string folder)
    {
        try
        {
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            var p = Marshal.StringToHGlobalUni(folder);
            try { SHChangeNotify(0x00001000, 0x0005, p, IntPtr.Zero); } finally { Marshal.FreeHGlobal(p); }
        }
        catch { }
    }
    static void Plain(string p) { if (File.Exists(p)) File.SetAttributes(p, FileAttributes.Normal); }

    public static void Apply(string folder, byte[] ico, string id)
    {
        var icoPath = Path.Combine(folder, IcoName); var ini = Path.Combine(folder, "desktop.ini");
        Plain(icoPath); Plain(ini);
        File.WriteAllBytes(icoPath, ico);
        var lines = new List<string>();
        if (File.Exists(ini)) lines = File.ReadAllText(ini).Replace("\r\n", "\n").Split('\n').Where(l => !l.StartsWith("IconResource=", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase)).ToList();
        int sec = lines.FindIndex(l => l.Trim().Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase));
        if (sec < 0) { lines.Insert(0, "[.ShellClassInfo]"); sec = 0; }
        lines.Insert(sec + 1, "IconResource=" + IcoName + ",0");
        File.WriteAllText(ini, string.Join("\r\n", lines.Where((l, i) => l.Length > 0 || i < lines.Count - 1)) + "\r\n", Encoding.Unicode);
        File.SetAttributes(icoPath, FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
        var di = new DirectoryInfo(folder); di.Attributes |= FileAttributes.ReadOnly;   // Windows only reads desktop.ini of a folder marked like this (writing files still works)
        Remember(folder, id); Notify(folder);
    }

    public static void Reset(string folder)
    {
        var icoPath = Path.Combine(folder, IcoName); var ini = Path.Combine(folder, "desktop.ini");
        if (File.Exists(ini))
        {
            Plain(ini);
            var lines = File.ReadAllText(ini).Replace("\r\n", "\n").Split('\n').Where(l => !l.StartsWith("IconResource=" + IcoName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (lines.All(l => l.Trim().Length == 0 || l.Trim().Equals("[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase))) File.Delete(ini);
            else { File.WriteAllText(ini, string.Join("\r\n", lines), Encoding.Unicode); File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System); }
        }
        if (File.Exists(icoPath)) { Plain(icoPath); File.Delete(icoPath); }
        Forget(folder); Notify(folder);
    }

    // which folders got an icon from MoveIt: path -> preset id or "custom"
    static string Store => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "folder_icons.json");
    static Dictionary<string, string> Load() { try { return File.Exists(Store) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Store)) ?? new() : new(); } catch { return new(); } }
    static void SaveAll(Dictionary<string, string> d) { try { Directory.CreateDirectory(Path.GetDirectoryName(Store)!); File.WriteAllText(Store, JsonSerializer.Serialize(d)); } catch { } }
    static void Remember(string f, string id) { var d = Load(); d[Path.GetFullPath(f)] = id; SaveAll(d); }
    static void Forget(string f) { var d = Load(); if (d.Remove(Path.GetFullPath(f))) SaveAll(d); }
    public static string? Current(string f) => Load().TryGetValue(Path.GetFullPath(f), out var id) ? id : null;

    // a folder that is synced through MoveIt gets the sync icon, unless the user already chose an icon for it
    public static void AutoSyncIcon(string folder)
    {
        try { if (Directory.Exists(folder) && Current(folder) == null) Apply(folder, PresetIco(SyncPreset), SyncPreset.Id); } catch { }
    }
}

// Sort the files of a folder into sub-folders. Nothing is deleted except sub-folders that are EMPTY after the move (and only if the person allowed it);
// every move is written to a journal of that folder, so "Undo sorting" works after a restart, after the background sorter and after several sorts.
public record OrgMove(string From, string To);

// What to do with sub-folders that already exist: IncludeSub = also sort the files inside them. Existing = keep | merge | ask.
public sealed record OrgOptions(bool IncludeSub = false, string Existing = "keep");

public sealed class OrgPlan
{
    public List<OrgMove> Moves = new();
    public List<string> NewDirs = new();        // sorted folders that do not exist yet (Move It will create them)
    public List<string> EmptyDirs = new();      // existing folders that are empty after the move (deleted only if the options say so)
}

public sealed class OrgJournal
{
    public string Folder { get; set; } = "";
    public List<OrgMove> Moves { get; set; } = new();          // newest last
    public List<string> Created { get; set; } = new();         // sub-folders that Move It made (only these may be removed again)
    public long TotalMoved { get; set; }                        // files moved so far (all time, not bounded)
    public DateTime? LastSorted { get; set; }
    public bool AskedSub { get; set; }                          // "remember my choice for this folder"
    public bool IncludeSub { get; set; }
    public string Existing { get; set; } = "keep";
}

public static class FolderOrganizer
{
    static readonly Dictionary<string, string[]> Types = new()
    {
        ["Images"] = new[] { "jpg", "jpeg", "png", "gif", "webp", "bmp", "heic", "svg", "tif", "tiff" },
        ["Videos"] = new[] { "mp4", "mkv", "avi", "mov", "wmv", "webm", "m4v", "3gp" },
        ["Audio"] = new[] { "mp3", "wav", "flac", "m4a", "aac", "ogg", "wma" },
        ["Documents"] = new[] { "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "rtf", "odt", "csv", "md" },
        ["Archives"] = new[] { "zip", "rar", "7z", "tar", "gz" },
        ["Programs"] = new[] { "exe", "msi", "apk", "bat" },
    };
    public const string SampleRules = "Big videos = .mp4 .mkv >500MB\nInvoices = .pdf name:invoice\nTiny files = <10KB";
    const int MaxJournalMoves = 20000;
    static string Dir(string name) => new string(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim().TrimEnd('.');

    sealed class Rule { public string Folder = ""; public List<string> Ext = new(), Name = new(); public List<(bool more, long bytes)> Size = new(); }

    static long? ParseSize(string t)
    {
        t = t.Trim().ToUpperInvariant(); long mul = 1;
        if (t.EndsWith("GB")) { mul = 1L << 30; t = t[..^2]; } else if (t.EndsWith("MB")) { mul = 1L << 20; t = t[..^2]; } else if (t.EndsWith("KB")) { mul = 1L << 10; t = t[..^2]; }
        return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 ? (long)(v * mul) : null;
    }

    static List<Rule> ParseRules(string text, out string? error)
    {
        error = null; var list = new List<Rule>(); int n = 0;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            n++; var line = raw.Trim(); if (line.Length == 0) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) { error = $"Rule {n}: write it like   Folder name = .pdf .docx >5MB"; return list; }
            var r = new Rule { Folder = Dir(line[..eq]) };
            if (r.Folder.Length == 0) { error = $"Rule {n}: the folder name is empty."; return list; }
            foreach (var tok in line[(eq + 1)..].Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (tok.StartsWith('.')) r.Ext.Add(tok[1..].ToLowerInvariant());
                else if (tok.StartsWith("name:", StringComparison.OrdinalIgnoreCase)) r.Name.Add(tok[5..].ToLowerInvariant());
                else if ((tok[0] == '>' || tok[0] == '<') && ParseSize(tok[1..]) is long b) r.Size.Add((tok[0] == '>', b));
                else { error = $"Rule {n}: I do not understand \"{tok}\". Use .ext, name:word, >100MB or <10KB."; return list; }
            }
            if (r.Ext.Count + r.Name.Count + r.Size.Count == 0) { error = $"Rule {n}: add at least one condition after the = sign."; return list; }
            list.Add(r);
        }
        return list;
    }

    static string? ByRule(List<Rule> rules, FileInfo f)
    {
        var ext = f.Extension.TrimStart('.').ToLowerInvariant(); var name = f.Name.ToLowerInvariant();
        foreach (var r in rules)
            if ((r.Ext.Count == 0 || r.Ext.Contains(ext)) && (r.Name.Count == 0 || r.Name.Any(name.Contains)) && r.Size.All(s => s.more ? f.Length > s.bytes : f.Length < s.bytes)) return r.Folder;
        return null;
    }

    // ---------------- journal (one file per folder, atomic write) ----------------
    static string JournalDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "organize");
    static readonly object jGate = new();
    static string Norm(string f) { try { return Path.GetFullPath(f).TrimEnd('\\', '/'); } catch { return f; } }
    static string JournalPath(string folder)
    {
        var h = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(Norm(folder).ToLowerInvariant()));
        return Path.Combine(JournalDir, Convert.ToHexString(h)[..16] + ".json");
    }
    public static OrgJournal LoadJournal(string folder)
    {
        lock (jGate)
        {
            try { var p = JournalPath(folder); if (File.Exists(p)) { var j = JsonSerializer.Deserialize<OrgJournal>(File.ReadAllText(p)); if (j != null) { j.Folder = Norm(folder); return j; } } } catch { }
            return new OrgJournal { Folder = Norm(folder) };
        }
    }
    static void SaveJournal(OrgJournal j)
    {
        lock (jGate)
        {
            try
            {
                Directory.CreateDirectory(JournalDir);
                if (j.Moves.Count > MaxJournalMoves) j.Moves.RemoveRange(0, j.Moves.Count - MaxJournalMoves);   // bounded size: the oldest entries go first
                var p = JournalPath(j.Folder); var tmp = p + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(j)); File.Move(tmp, p, true);                  // write + replace = never a half-written journal
            }
            catch { }
        }
    }
    public static void SaveChoice(string folder, OrgOptions o) { var j = LoadJournal(folder); j.AskedSub = true; j.IncludeSub = o.IncludeSub; j.Existing = o.Existing; SaveJournal(j); }
    public static OrgOptions? SavedChoice(string folder) { var j = LoadJournal(folder); return j.AskedSub ? new OrgOptions(j.IncludeSub, j.Existing) : null; }
    public static bool HasUndo(string folder) => LoadJournal(folder).Moves.Count > 0;
    public static (long total, DateTime? last, int undoable) Stats(string folder) { var j = LoadJournal(folder); return (j.TotalMoved, j.LastSorted, j.Moves.Count); }

    // ---------------- planning ----------------
    // sub-folders of root that already exist and are the person's own (not made by MOVE IT, not hidden / system / link / protected)
    static bool OwnSubDir(string dir, HashSet<string> created)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            if ((di.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) return false;
            if (di.Name.StartsWith(".", StringComparison.Ordinal)) return false;
            if (created.Contains(Norm(dir).ToLowerInvariant())) return false;
            if (StorageManagerEngine.IsProtected(dir)) return false;
            return true;
        }
        catch { return false; }
    }
    static HashSet<string> CreatedSet(OrgJournal j) => new(j.Created.Select(x => Norm(x).ToLowerInvariant()));

    public static List<string> ExistingSubFolders(string root)
    {
        var created = CreatedSet(LoadJournal(root));
        try { return Directory.EnumerateDirectories(root).Where(d => OwnSubDir(d, created)).ToList(); } catch { return new(); }
    }

    // mode: type | size | date | custom
    public static List<OrgMove> Plan(string root, string mode, string rulesText, out string? error) => PlanFull(root, mode, rulesText, new OrgOptions(), out error).Moves;

    public static OrgPlan PlanFull(string root, string mode, string rulesText, OrgOptions opt, out string? error)
    {
        error = null; var plan = new OrgPlan();
        var rules = mode == "custom" ? ParseRules(rulesText, out error) : new List<Rule>();
        if (error != null) return plan;
        if (mode == "custom" && rules.Count == 0) { error = "Write at least one rule."; return plan; }
        var created = CreatedSet(LoadJournal(root));

        var files = new List<string>(); var visited = new List<string>();   // visited = own sub-folders that were entered (candidates for deleting)
        try { files.AddRange(Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)); } catch (Exception ex) { error = ex.Message; return plan; }
        if (opt.IncludeSub)
        {
            void Walk(string dir, int depth)
            {
                if (depth > 8) return;
                IEnumerable<string> subs; try { subs = Directory.EnumerateDirectories(dir).ToList(); } catch { return; }
                foreach (var d in subs)
                {
                    if (!OwnSubDir(d, created)) continue;     // never Move It's own folders, never hidden / system / app folders
                    visited.Add(d);
                    try { files.AddRange(Directory.EnumerateFiles(d, "*", SearchOption.TopDirectoryOnly)); } catch { }
                    Walk(d, depth + 1);
                }
            }
            Walk(root, 1);
        }

        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            var f = new FileInfo(path); var n = f.Name;
            if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || n.StartsWith(".moveit", StringComparison.OrdinalIgnoreCase) || n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            string? sub = mode switch
            {
                "type" => Types.FirstOrDefault(t => t.Value.Contains(f.Extension.TrimStart('.').ToLowerInvariant())).Key ?? "Other",
                "size" => f.Length < (1L << 20) ? "Small (under 1 MB)" : f.Length < (100L << 20) ? "Medium (1 to 100 MB)" : f.Length < (1L << 30) ? "Large (100 MB to 1 GB)" : "Huge (over 1 GB)",
                "date" => f.LastWriteTime.ToString("yyyy-MM"),
                _ => ByRule(rules, f)
            };
            if (sub == null) continue;
            var target = Path.Combine(root, sub);
            if (string.Equals(Norm(Path.GetDirectoryName(path)!), Norm(target), StringComparison.OrdinalIgnoreCase)) continue;   // already in the right folder
            plan.Moves.Add(new OrgMove(path, Path.Combine(target, n)));
            if (!Directory.Exists(target) && seenTargets.Add(target)) plan.NewDirs.Add(target);
        }

        // folders that would be empty after the move (deepest first): every child is a moved file or a folder that is deleted too
        if (opt.IncludeSub && opt.Existing != "keep")
        {
            var moved = new HashSet<string>(plan.Moves.Select(m => m.From), StringComparer.OrdinalIgnoreCase);
            var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in visited.OrderByDescending(x => x.Length))
            {
                try
                {
                    bool empty = Directory.EnumerateFileSystemEntries(d).All(e => moved.Contains(e) || gone.Contains(e));
                    if (empty) { gone.Add(d); plan.EmptyDirs.Add(d); }
                }
                catch { }
            }
        }
        return plan;
    }

    // ---------------- apply ----------------
    static string Unique(string to)
    {
        if (!File.Exists(to) && !Directory.Exists(to)) return to;
        var dir = Path.GetDirectoryName(to)!; var nm = Path.GetFileNameWithoutExtension(to); var ex = Path.GetExtension(to);
        for (int i = 2; ; i++) { var c = Path.Combine(dir, $"{nm} ({i}){ex}"); if (!File.Exists(c) && !Directory.Exists(c)) return c; }
    }

    // Moves the files, writes them to the journal of the folder and (only when allowed) deletes the folders that are empty now.
    // Never overwrites, never deletes a folder that still holds anything.
    public static (int moved, List<string> errors, int deletedDirs) Apply(string root, OrgPlan plan, bool deleteEmpty)
    {
        var done = new List<OrgMove>(); var errors = new List<string>(); var made = new List<string>();
        foreach (var m in plan.Moves)
        {
            try
            {
                var dir = Path.GetDirectoryName(m.To)!;
                if (!Directory.Exists(dir)) { Directory.CreateDirectory(dir); made.Add(dir); }
                var to = Unique(m.To); File.Move(m.From, to); done.Add(new OrgMove(m.From, to));
            }
            catch (Exception ex) { errors.Add(Path.GetFileName(m.From) + ": " + ex.Message); }
        }
        int del = 0;
        if (deleteEmpty)
            foreach (var d in plan.EmptyDirs.OrderByDescending(x => x.Length))
                try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) { Directory.Delete(d); del++; } } catch { }
        if (done.Count > 0 || made.Count > 0) Record(root, done, made);
        return (done.Count, errors, del);
    }

    public static (int moved, List<string> errors, int deletedDirs) Apply(string root, List<OrgMove> moves) => Apply(root, new OrgPlan { Moves = moves }, false);

    // background sorter: same moves, same journal (so "Undo sorting" also covers files that were sorted while the person was away)
    public static int ApplyQuiet(string root, List<OrgMove> plan) => Apply(root, new OrgPlan { Moves = plan }, false).moved;

    static void Record(string root, List<OrgMove> done, List<string> made)
    {
        lock (jGate)
        {
            var j = LoadJournal(root);
            j.Moves.AddRange(done); j.TotalMoved += done.Count; if (done.Count > 0) j.LastSorted = DateTime.Now;
            foreach (var d in made) if (!j.Created.Contains(d, StringComparer.OrdinalIgnoreCase)) j.Created.Add(d);
            SaveJournal(j);
        }
    }

    // ---------------- undo ----------------
    // Puts every recorded file back (newest first). A name that is taken gets "(2)" - nothing is overwritten.
    // Removes only sub-folders that MOVE IT created and that are empty now.
    public static (int back, List<string> errors) Undo(string root)
    {
        var errors = new List<string>(); int back = 0;
        var j = LoadJournal(root);
        if (j.Moves.Count == 0) return (0, new List<string> { "Nothing to undo for this folder." });
        var left = new List<OrgMove>();
        for (int i = j.Moves.Count - 1; i >= 0; i--)
        {
            var m = j.Moves[i];
            try
            {
                if (!File.Exists(m.To)) { errors.Add(Path.GetFileName(m.To) + ": not there any more (moved or deleted)"); continue; }   // nothing more to do for this entry
                var dir = Path.GetDirectoryName(m.From)!; if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.Move(m.To, Unique(m.From)); back++;
            }
            catch (Exception ex) { errors.Add(Path.GetFileName(m.To) + ": " + ex.Message); left.Add(m); }   // stays in the journal, so Undo can be tried again
        }
        j.Moves = left; left.Reverse();
        RemoveEmptyCreated(j);
        SaveJournal(j);
        return (back, errors);
    }

    // Move EVERYTHING that is inside the sub-folders MOVE IT made back into the main folder, then remove those folders if they are empty.
    public static (int back, List<string> errors) UnsortAll(string root)
    {
        var errors = new List<string>(); int back = 0;
        var j = LoadJournal(root);
        foreach (var d in j.Created.Where(Directory.Exists).OrderByDescending(x => x.Length).ToList())
        {
            IEnumerable<string> files; try { files = Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).ToList(); } catch (Exception ex) { errors.Add(Path.GetFileName(d) + ": " + ex.Message); continue; }
            foreach (var f in files)
            {
                try
                {
                    var name = Path.GetFileName(f);
                    if ((File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;   // never touch hidden / system files
                    File.Move(f, Unique(Path.Combine(root, name))); back++;
                }
                catch (Exception ex) { errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
            }
        }
        j.Moves.Clear();
        RemoveEmptyCreated(j);
        SaveJournal(j);
        return (back, errors);
    }

    static void RemoveEmptyCreated(OrgJournal j)
    {
        foreach (var d in j.Created.OrderByDescending(x => x.Length).ToList())
        {
            try
            {
                if (!Directory.Exists(d)) { j.Created.Remove(d); continue; }
                if (!Directory.EnumerateFileSystemEntries(d).Any()) { Directory.Delete(d); j.Created.Remove(d); }
            }
            catch { }
        }
    }
}
