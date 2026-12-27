using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MoveIt;

// Size: the tunnel program (cloudflared.exe, about 40 MB) is NOT inside the direct build any more. The first time the person starts "Share globally", Move It offers to
// download it ONCE from the official cloudflare release (the exact version pinned in tools/cloudflared.pin, built into MoveIt.dll as "CloudflaredVersion"), and keeps it only when
// its SHA-256 is exactly the pinned one ("CloudflaredSha256"). It is then started by the same GlobalLinkSupport check as before (hash again right before the start).
// The Store edition NEVER downloads a program: there cloudflared.exe stays inside the package (Store policy: an app must not fetch code and run it).
// Read through (size ceiling, SHA-256 while writing, rename only on an exact match); NOT yet compiled with the app (needs the Windows build).
public static class OnDemandBinaries
{
    const long MaxBytes = 200L * 1024 * 1024;   // a sane ceiling; the real file is about 40 MB
    static readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly Regex VersionOk = new(@"^[0-9A-Za-z._-]{1,32}$", RegexOptions.Compiled);

    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "OnDemand");
    public static string CloudflaredPath => Path.Combine(Folder, "cloudflared.exe");

    public static string PinnedVersion { get; } = ReadMeta("CloudflaredVersion");

    internal static string ReadMeta(string key)
    {
        try { foreach (var a in typeof(OnDemandBinaries).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()) if (a.Key == key) return a.Value ?? ""; } catch { }
        return "";
    }

    // pure: the one address a download may come from
    public static string? CloudflaredUrl(string version) =>
        VersionOk.IsMatch(version ?? "") ? $"https://github.com/cloudflare/cloudflared/releases/download/{version}/cloudflared-windows-amd64.exe" : null;

    // direct build only, and only when a version AND a SHA-256 are pinned
    public static bool CanDownloadCloudflared =>
        !StoreEdition.IsStore && StoreEdition.Allows(StoreFeature.GlobalLink) && CloudflaredUrl(PinnedVersion) != null && GlobalLinkSupport.PinnedSha256.Length == 64;

    public static async Task<(bool Ok, string Why)> EnsureCloudflaredAsync(IProgress<double>? progress, CancellationToken ct)
    {
        if (!CanDownloadCloudflared) return (false, "This copy of Move It cannot download the tunnel program.");
        return await DownloadPinnedAsync(CloudflaredUrl(PinnedVersion)!, CloudflaredPath, GlobalLinkSupport.PinnedSha256, progress, ct);
    }

    // ---------------------------------------------------------------- the phone app (MoveIt-Companion.apk), optional, same rules
    // It is never started on the PC: it is only served to a phone (ApkOneShot / WebShare). The address and the SHA-256 are built into MoveIt.dll by CI (CompanionApkUrl / CompanionApkSha256);
    // without them the .apk is inside the package and none of this runs.
    const string ApkUrlPrefix = "https://github.com/Aryangupta-builds/Move-it/releases/download/";
    public static string ApkPath => Path.Combine(Folder, "MoveIt-Companion.apk");
    public static string PinnedApkUrl { get; } = ReadMeta("CompanionApkUrl");
    public static string PinnedApkSha256 { get; } = ReadMeta("CompanionApkSha256");

    // pure: only our own release page, https, a plain file name, and a 64-digit hash
    public static bool ApkPinOk(string url, string sha) =>
        url != null && url.StartsWith(ApkUrlPrefix, StringComparison.Ordinal) && url.EndsWith("/MoveIt-Companion.apk", StringComparison.Ordinal) && url.Length < 200 && !url.Contains("..")
        && sha != null && Regex.IsMatch(sha, "^[0-9A-Fa-f]{64}$");

    public static bool CanDownloadApk => ApkPinOk(PinnedApkUrl, PinnedApkSha256);

    // true = the file is there (already, or just downloaded and verified). A file that is already there is hashed again before it is trusted.
    public static async Task<bool> TryEnsureCompanionApkAsync(IProgress<double>? progress = null)
    {
        try
        {
            if (!CanDownloadApk) return false;
            if (File.Exists(ApkPath))
            {
                using var fs = File.OpenRead(ApkPath);
                if (string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(fs)), PinnedApkSha256, StringComparison.OrdinalIgnoreCase)) return true;
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            return (await DownloadPinnedAsync(PinnedApkUrl, ApkPath, PinnedApkSha256, progress, cts.Token)).Ok;
        }
        catch { return false; }
    }

    // one download routine for every pinned file: size ceiling, SHA-256 while writing, rename only when the hash is exactly the pinned one
    static async Task<(bool Ok, string Why)> DownloadPinnedAsync(string url, string dest, string pinnedSha256, IProgress<double>? progress, CancellationToken ct)
    {
        var part = dest + ".part";
        try
        {
            Directory.CreateDirectory(Folder);
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return (false, "The download server answered with an error (" + (int)resp.StatusCode + "). Try again later.");
            long total = resp.Content.Headers.ContentLength ?? -1;
            if (total > MaxBytes) return (false, "The file is larger than expected, so it was not downloaded.");
            using var sha = SHA256.Create(); long got = 0;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buf = new byte[81920]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    got += n; if (got > MaxBytes) return (false, "The file is larger than expected, so it was not kept.");
                    sha.TransformBlock(buf, 0, n, null, 0); await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    if (total > 0) progress?.Report(got * 100.0 / total);
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (!string.Equals(Convert.ToHexString(sha.Hash!), pinnedSha256, StringComparison.OrdinalIgnoreCase))
                return (false, "The downloaded file is not the one Move It was built for (its check number is different), so it was deleted.");
            File.Move(part, dest, true);
            return (true, "");
        }
        catch (OperationCanceledException) { return (false, "Download cancelled."); }
        catch (Exception ex) { return (false, "Could not download: " + Plain.Why(ex)); }
        finally { try { if (File.Exists(part)) File.Delete(part); } catch { } }
    }
}
