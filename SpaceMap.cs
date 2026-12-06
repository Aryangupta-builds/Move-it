using System.IO.Enumeration;
using System.Text;

namespace MoveIt;

// STORAGE MANAGER engine: walks a whole drive (or one folder) and builds a folder-size tree. READ-ONLY, it never deletes anything.
// Also keeps the biggest files and the biggest OLD files (not changed for a year) while it walks, so no second scan is needed.

public sealed class SpaceNode
{
    public required string Name { get; set; }
    public required string FullPath { get; init; }
    public SpaceNode? Parent { get; init; }
    public long FileBytes { get; set; }      // files directly in this folder
    public int FileCount { get; set; }
    public long Size { get; set; }           // this folder with everything below it
    public List<SpaceNode> Children { get; set; } = new();
}

public sealed record SpaceFile(string FullPath, long Size, DateTime Modified);

public sealed class SpaceScanner
{
    // keeps the N biggest files seen so far, from many threads
    sealed class Top
    {
        readonly int cap; long floor; readonly object gate = new(); readonly List<SpaceFile> list = new();
        public Top(int cap, long minBytes) { this.cap = cap; floor = minBytes; }
        public void Offer(string path, long len, DateTime mod)
        {
            if (len <= Interlocked.Read(ref floor)) return;
            lock (gate)
            {
                list.Add(new SpaceFile(path, len, mod));
                if (list.Count > cap * 2)
                {
                    list.Sort((a, b) => b.Size.CompareTo(a.Size));
                    list.RemoveRange(cap, list.Count - cap);
                    Interlocked.Exchange(ref floor, list[^1].Size);
                }
            }
        }
        public List<SpaceFile> Items { get { lock (gate) return list.OrderByDescending(x => x.Size).Take(cap).ToList(); } }
    }

    public const long BigMin = 50L * 1024 * 1024, OldMin = 20L * 1024 * 1024;
    public static readonly TimeSpan OldAge = TimeSpan.FromDays(365);

    long files, bytes;
    readonly Top big = new(100, BigMin), old = new(60, OldMin);
    DateTime oldCutoffUtc;

    public long Files => Interlocked.Read(ref files);
    public long Bytes => Interlocked.Read(ref bytes);
    public IReadOnlyList<SpaceFile> BigFiles => big.Items;
    public IReadOnlyList<SpaceFile> OldFiles => old.Items;
    public int Unreadable;   // folders that could not be opened

    static readonly EnumerationOptions Flat = new() { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false };

    public SpaceNode Scan(string root, CancellationToken ct = default)
    {
        oldCutoffUtc = DateTime.UtcNow - OldAge;
        var node = new SpaceNode { Name = root, FullPath = root };
        ScanNode(node, 0, ct);
        return node;
    }

    void ScanNode(SpaceNode node, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dirs = new List<SpaceNode>();
        long fileBytes = 0; int fileCount = 0;
        try
        {
            var e = new FileSystemEnumerable<(string Name, bool Dir, long Len, DateTime Mod)>(node.FullPath,
                (ref FileSystemEntry x) => (x.FileName.ToString(), x.IsDirectory, x.IsDirectory ? 0 : x.Length, x.LastWriteTimeUtc.UtcDateTime), Flat);
            foreach (var (name, dir, len, mod) in e)
            {
                if (dir) { dirs.Add(new SpaceNode { Name = name, FullPath = Path.Combine(node.FullPath, name), Parent = node }); continue; }
                fileBytes += len; fileCount++;
                if (len > BigMin) big.Offer(Path.Combine(node.FullPath, name), len, mod.ToLocalTime());
                if (len > OldMin && mod < oldCutoffUtc) old.Offer(Path.Combine(node.FullPath, name), len, mod.ToLocalTime());
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { Interlocked.Increment(ref Unreadable); }

        node.FileBytes = fileBytes; node.FileCount = fileCount;
        Interlocked.Add(ref files, fileCount); Interlocked.Add(ref bytes, fileBytes);

        // the top levels run in parallel (the drive root has a few big folders), the deeper ones one after the other
        if (depth < 3 && dirs.Count > 1) Parallel.ForEach(dirs, new ParallelOptions { CancellationToken = ct }, d => ScanNode(d, depth + 1, ct));
        else foreach (var d in dirs) ScanNode(d, depth + 1, ct);

        dirs.Sort((a, b) => b.Size.CompareTo(a.Size));
        node.Children = dirs;
        node.Size = fileBytes + dirs.Sum(d => d.Size);
    }
}

// a plain-text report of what takes up a drive: a folder tree down to a few levels plus the biggest files, with full paths.
// Easy to read, share, or paste into an assistant to ask what is safe to remove.
public static class SpaceReport
{
    public const int MaxDepth = 5;
    public const long MinFolderSize = 500L * 1024 * 1024;

    public static string Build(SpaceNode root, string rootPath, IEnumerable<SpaceFile> bigFiles, long? driveTotal, long? driveFree, DateTime when)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Move It space report · {rootPath} · {when:yyyy-MM-dd HH:mm}");
        if (driveTotal is { } total && driveFree is { } free) sb.AppendLine($"{CleanFmt.Bytes(total - free)} used of {CleanFmt.Bytes(total)}, {CleanFmt.Bytes(free)} free");
        sb.AppendLine($"Folders shown down to {MaxDepth} levels and {CleanFmt.Bytes(MinFolderSize)} or more.");
        sb.AppendLine();
        const string fh = "Biggest folders", gh = "Biggest files";
        sb.AppendLine(fh); sb.AppendLine(new string('-', fh.Length));
        void Walk(SpaceNode node, int depth)
        {
            foreach (var child in node.Children.Where(c => c.Size >= MinFolderSize).OrderByDescending(c => c.Size))
            {
                sb.Append(CleanFmt.Bytes(child.Size).PadLeft(10)).Append("  ").Append(new string(' ', depth * 2)).AppendLine(child.FullPath);
                if (depth + 1 < MaxDepth) Walk(child, depth + 1);
            }
        }
        Walk(root, 0);
        sb.AppendLine();
        sb.AppendLine(gh); sb.AppendLine(new string('-', gh.Length));
        foreach (var f in bigFiles.OrderByDescending(f => f.Size)) sb.Append(CleanFmt.Bytes(f.Size).PadLeft(10)).Append("  ").AppendLine(f.FullPath);
        return sb.ToString();
    }
}
