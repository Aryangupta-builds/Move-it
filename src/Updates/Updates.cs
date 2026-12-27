using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
namespace MoveIt;

// Update manifest (JSON) published at the official update source:
// { "version": "1.3.1", "notes": "what changed", "installerUrl": "https://.../MOVE-IT-Setup.exe", "sha256": "64 hex chars" }
public sealed record UpdateInfo(string Version, string Notes, string InstallerUrl, string Sha256);

public static class Updater
{
    // the only address Move It asks for updates: the latest published GitHub release (contacted only when the person presses "Check for updates")
    public const string LatestReleaseApi = "https://api.github.com/repos/Aryangupta-builds/Move-it/releases/latest";

    // The publisher that signs every release (the Subject of the Authenticode certificate, for example "CN=Example Publisher, O=Example, C=US").
    // An update is installed only if its SHA-256 matches AND its signature is valid AND the signer is exactly this subject.
    // Two ways to pin it, the build value wins: CI sets the environment variable MOVEIT_SIGNER_SUBJECT (GitHub variable SIGNER_SUBJECT), which MoveIt.csproj builds into
    // MoveIt.dll as assembly metadata "PinnedSignerSubject"; or the subject is written into SourceSignerSubject below.
    // Both empty = nothing is trusted: updates are refused (fail closed), and a release tag fails its signer check (tools/release_checks.py signer).
    public const string SourceSignerSubject = "";
    public static string PinnedSignerSubject { get; } = PinnedFrom(OnDemandBinaries.ReadMeta("PinnedSignerSubject"), SourceSignerSubject);

    // pure: the build value when there is one, else the source value, else "" (never anything else, never a guess)
    internal static string PinnedFrom(string? built, string? source) =>
        !string.IsNullOrWhiteSpace(built) ? built.Trim() : (source ?? "").Trim();

    static readonly HttpClient http = CreateClient();
    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MoveIt-UpdateCheck");   // GitHub's API rejects requests without a User-Agent
        return c;
    }

    public static bool IsNewer(string latest, string current) =>
        Version.TryParse(latest, out var a) && Version.TryParse(current, out var b) && a > b;

    // Returns null when the source is fine but there is nothing newer. Throws with a readable message on any problem.
    public static async Task<UpdateInfo?> CheckAsync(string manifestUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(manifestUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("The update source must be a valid https:// address.");
        using var resp = await http.GetAsync(u, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("No published release was found at the update source, so there is nothing to download. Check your internet connection and try again later.");
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);
        UpdateInfo m;
        using (var doc = JsonDocument.Parse(json))
            m = doc.RootElement.TryGetProperty("tag_name", out _) ? await FromGitHubRelease(doc.RootElement, ct)
                : JsonSerializer.Deserialize(json, AppJsonCaseInsensitive.Default.UpdateInfoRecord)
                  ?? throw new InvalidOperationException("The update source returned no data.");
        if (!Uri.TryCreate(m.InstallerUrl, UriKind.Absolute, out var iu) || iu.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("The update source gave an installer address that is not https.");
        return IsNewer(m.Version, AppInfo.Version) ? m : null;
    }

    // GitHub "latest release" JSON: needs assets MOVE-IT-Setup.exe and MOVE-IT-Setup.exe.sha256 (build.yml already makes both).
    static async Task<UpdateInfo> FromGitHubRelease(JsonElement r, CancellationToken ct)
    {
        string tag = (r.GetProperty("tag_name").GetString() ?? "").TrimStart('v', 'V');
        string notes = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        string exe = "", sha = "";
        if (r.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString(); var url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (name == "MOVE-IT-Setup.exe") exe = url;
                else if (name == "MOVE-IT-Setup.exe.sha256") sha = url;
            }
        if (exe == "" || sha == "") throw new InvalidOperationException("The release has no MOVE-IT-Setup.exe with its .sha256 file, so it cannot be verified.");
        var hash = (await http.GetStringAsync(sha, ct)).Trim().Split(' ', '\t', '\r', '\n')[0];
        return new UpdateInfo(tag, notes, exe, hash);
    }

    // Downloads into the person's own app folder, checks SHA-256 against the manifest, then the Authenticode signature and the pinned publisher.
    // A file that fails any check is deleted and never returned, and nothing is run from here without all of them.
    public static async Task<string> DownloadVerifiedAsync(UpdateInfo info, IProgress<double>? prog, CancellationToken ct = default)
    {
        if (info.Sha256.Length != 64) throw new InvalidOperationException("The update has no valid SHA-256 checksum, so it will not be installed.");
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "updates", Guid.NewGuid().ToString("N"));   // private to this person, not guessable
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"MOVE-IT-Setup-{Path.GetFileName(info.Version)}.exe");
        try
        {
            using var r = await http.GetAsync(info.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            r.EnsureSuccessStatusCode();
            long total = r.Content.Headers.ContentLength ?? 0, got = 0;
            using (var src = await r.Content.ReadAsStreamAsync(ct))
            using (var dst = File.Create(path))
            {
                var buf = new byte[81920]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await dst.WriteAsync(buf.AsMemory(0, n), ct); got += n; if (total > 0) prog?.Report(got * 100.0 / total); }
            }
            string hash;
            using (var fs = File.OpenRead(path)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!hash.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded file does not match its checksum. It was deleted and not installed.");
            Authenticode.Require(path, PinnedSignerSubject);   // unsigned, tampered or another publisher: refused here
            return path;
        }
        catch { try { File.Delete(path); Directory.Delete(dir); } catch { } throw; }
    }
}
