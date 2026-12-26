using System.Reflection;
using System.Security.Cryptography;

namespace MoveIt;

// Phase 13: is "Share globally" really able to run in this copy of Move It? The tunnel is the cloudflared.exe that ships INSIDE the app (nothing is
// downloaded later, nothing else is ever started). This file answers three questions before that program is launched: is the edition allowed to use it,
// is the file there, and is it exactly the file that was pinned at build time (tools/cloudflared.pin, SHA-256, embedded into MoveIt.dll by MoveIt.csproj).
// A missing, unpinned or changed file is never started, and the screens say which of the three it is (no fake "available").
public enum GlobalLinkStatus { Ready, NotInEdition, NotBundled, NotPinned, HashMismatch }

public static class GlobalLinkSupport
{
    /// SHA-256 of cloudflared-windows-amd64.exe that this build was made for (hex, 64 chars). Empty when tools/cloudflared.pin is UNSET.
    public static string PinnedSha256 { get; } = ReadPinned();

    static string ReadPinned()
    {
        try
        {
            foreach (var a in typeof(GlobalLinkSupport).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
                if (a.Key == "CloudflaredSha256") return IsHex64(a.Value) ? a.Value!.ToUpperInvariant() : "";
        }
        catch { }
        return "";
    }

    static bool IsHex64(string? s) => s != null && s.Length == 64 && s.All(Uri.IsHexDigit);

    /// pure (testable). actualSha = hash of the file on disk (only needed when it exists and a pin is set). A development build (debug) may run an unpinned file the developer put there.
    public static GlobalLinkStatus Evaluate(bool editionAllows, bool exeFound, string pinned, string? actualSha, bool debugBuild)
    {
        if (!editionAllows) return GlobalLinkStatus.NotInEdition;
        if (!exeFound) return GlobalLinkStatus.NotBundled;
        if (!IsHex64(pinned)) return debugBuild ? GlobalLinkStatus.Ready : GlobalLinkStatus.NotPinned;
        return string.Equals(pinned, actualSha, StringComparison.OrdinalIgnoreCase) ? GlobalLinkStatus.Ready : GlobalLinkStatus.HashMismatch;
    }

    /// plain sentence for the person. Empty when Ready.
    public static string Reason(GlobalLinkStatus s) => s switch
    {
        GlobalLinkStatus.Ready => "",
        GlobalLinkStatus.NotInEdition => "Share globally is not part of this edition of Move It.",
        GlobalLinkStatus.NotBundled => StoreEdition.IsStore ? "The internet tunnel program is not inside this copy of Move It." : "The internet tunnel program has not been downloaded yet. Move It offers to download it (about 40 MB, checked against a fixed number) when you start \"Share globally\".",
        GlobalLinkStatus.NotPinned => "The internet tunnel program in this copy of Move It was not checked at build time, so Move It will not start it.",
        _ => "The internet tunnel program in this copy of Move It is not the one it was built with (the file changed), so Move It will not start it. Reinstall Move It.",
    };

    static readonly object gate = new();
    static string cachePath = ""; static long cacheLen, cacheTicks; static GlobalLinkStatus cacheStatus;

#if DEBUG
    const bool Debug = true;
#else
    const bool Debug = false;
#endif

    /// checks the real file. A result is kept per file (path, size, write time), so the 40 MB file is hashed once per change, not once per screen. force = hash again now (done right before the program is started).
    public static GlobalLinkStatus Check(out string? path, bool force = false)
    {
        path = QuickTunnel.ExePath();
        bool allows = StoreEdition.Allows(StoreFeature.GlobalLink);
        if (!allows || path == null) return Evaluate(allows, path != null, PinnedSha256, null, Debug);
        try
        {
            var fi = new FileInfo(path);
            lock (gate)
            {
                if (!force && cachePath == path && cacheLen == fi.Length && cacheTicks == fi.LastWriteTimeUtc.Ticks) return cacheStatus;
                string? sha = null;
                if (IsHex64(PinnedSha256))
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) sha = Convert.ToHexString(SHA256.HashData(fs));
                var st = Evaluate(true, true, PinnedSha256, sha, Debug);
                cachePath = path; cacheLen = fi.Length; cacheTicks = fi.LastWriteTimeUtc.Ticks; cacheStatus = st;
                return st;
            }
        }
        catch { path = null; return GlobalLinkStatus.NotBundled; }   // unreadable = not usable (fail closed)
    }
}
