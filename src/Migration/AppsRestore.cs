using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MoveIt;

// PHASE 12 (apps and settings), logic only, no screen code.
//  - programs are never copied (OsGuard keeps Program Files out): they are installed again from winget's official source
//  - settings are restored only for a short list of known apps, only from files the old laptop sent on purpose, only to their own known place
//  - what can NOT move is listed, with what to do by hand

// ---------- settings of supported apps ----------
public sealed record AppSettingItem(string Base, string Sub, bool IsDir, string Prefix);   // Base: "roaming" (AppData\Roaming), "local" (AppData\Local) or "profile" (C:\Users\name)
public sealed record AppSetting(string Key, string Name, string[] NameStarts, string[] Processes, bool AlreadySent, bool CheckSecrets, AppSettingItem[] Items);

public static class AppSettingsCatalog
{
    static string BaseDir(string b) => b switch
    {
        "roaming" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "local" => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        _ => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
    };

    // AlreadySent = MigrationCatalog.DevSettings() already sent these two before Phase 12 (same DestPrefix), so they are only restored here, not sent twice.
    public static readonly AppSetting[] All =
    {
        new("vscode", "Visual Studio Code", new[] { "Microsoft Visual Studio Code" }, new[] { "Code" }, true, false, new AppSettingItem[]
        {
            new("roaming", "Code/User/settings.json", false, "DevSettings/VSCode"),
            new("roaming", "Code/User/keybindings.json", false, "DevSettings/VSCode"),
            new("roaming", "Code/User/snippets", true, "DevSettings/VSCode/snippets"),
        }),
        new("terminal", "Windows Terminal", Array.Empty<string>(), new[] { "WindowsTerminal" }, true, false, new AppSettingItem[]
        {
            new("local", "Packages/Microsoft.WindowsTerminal_8wekyb3d8bbwe/LocalState/settings.json", false, "DevSettings/WindowsTerminal"),
        }),
        // Bookmarks only (the file the old laptop sent). Restored only while the browser is closed; the new laptop's own file is copied to .moveit-backup first.
        new("chrome", "Chrome bookmarks", new[] { "Google Chrome" }, new[] { "chrome" }, true, false, new AppSettingItem[]
        {
            new("local", "Google/Chrome/User Data/Default/Bookmarks", false, "Browser/Chrome"),
        }),
        new("edge", "Edge bookmarks", new[] { "Microsoft Edge" }, new[] { "msedge" }, true, false, new AppSettingItem[]
        {
            new("local", "Microsoft/Edge/User Data/Default/Bookmarks", false, "Browser/Edge"),
        }),
        new("notepadpp", "Notepad++", new[] { "Notepad++" }, new[] { "notepad++" }, false, false, new AppSettingItem[]
        {
            new("roaming", "Notepad++/config.xml", false, "AppSettings/NotepadPP"),
            new("roaming", "Notepad++/shortcuts.xml", false, "AppSettings/NotepadPP"),
            new("roaming", "Notepad++/stylers.xml", false, "AppSettings/NotepadPP"),
            new("roaming", "Notepad++/contextMenu.xml", false, "AppSettings/NotepadPP"),
            new("roaming", "Notepad++/userDefineLang.xml", false, "AppSettings/NotepadPP"),
            new("roaming", "Notepad++/themes", true, "AppSettings/NotepadPP/themes"),
            new("roaming", "Notepad++/userDefineLangs", true, "AppSettings/NotepadPP/userDefineLangs"),
        }),
        // Chromium browsers: bookmarks only, like Chrome and Edge (sent by MigrationCatalog.Browser).
        new("brave", "Brave bookmarks", new[] { "Brave" }, new[] { "brave" }, true, false, new AppSettingItem[]
        {
            new("local", "BraveSoftware/Brave-Browser/User Data/Default/Bookmarks", false, "Browser/Brave"),
        }),
        new("vivaldi", "Vivaldi bookmarks", new[] { "Vivaldi" }, new[] { "vivaldi" }, true, false, new AppSettingItem[]
        {
            new("local", "Vivaldi/User Data/Default/Bookmarks", false, "Browser/Vivaldi"),
        }),
        new("terminalpreview", "Windows Terminal Preview", Array.Empty<string>(), new[] { "WindowsTerminal" }, false, false, new AppSettingItem[]
        {
            new("local", "Packages/Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe/LocalState/settings.json", false, "AppSettings/WindowsTerminalPreview"),
        }),
        // PowerToys: its main settings and the Keyboard Manager remaps. No logs, no update installers. Checked for secrets like Git.
        new("powertoys", "PowerToys", new[] { "PowerToys" }, new[] { "PowerToys" }, false, true, new AppSettingItem[]
        {
            new("local", "Microsoft/PowerToys/settings.json", false, "AppSettings/PowerToys"),
            new("local", "Microsoft/PowerToys/Keyboard Manager/default.json", false, "AppSettings/PowerToys/KeyboardManager"),
        }),
        // Sublime Text: preferences and key bindings only (not plug-in packages, not the licence).
        new("sublime", "Sublime Text", new[] { "Sublime Text" }, new[] { "sublime_text" }, false, true, new AppSettingItem[]
        {
            new("roaming", "Sublime Text/Packages/User/Preferences.sublime-settings", false, "AppSettings/SublimeText"),
            new("roaming", "Sublime Text/Packages/User/Default (Windows).sublime-keymap", false, "AppSettings/SublimeText"),
        }),
        // .gitconfig has your name, e-mail and aliases. It is restored only if it holds no password, token or secret (CheckSecrets).
        new("git", "Git", new[] { "Git version", "Git" }, new[] { "git" }, false, true, new AppSettingItem[]
        {
            new("profile", ".gitconfig", false, "AppSettings/Git"),
        }),
    };

    public static string Target(AppSettingItem i) => Path.Combine(BaseDir(i.Base), i.Sub.Replace('/', '\\'));

    // What the sender adds to the "Development data" group (added to MigrationCatalog.DevSettings()).
    public static List<ScanRoot> NewRoots()
    {
        var l = new List<ScanRoot>();
        foreach (var a in All)
        {
            if (a.AlreadySent) continue;
            foreach (var i in a.Items)
                l.Add(new ScanRoot { Category = "Development data", Name = a.Name + " settings (" + Path.GetFileName(i.Sub) + ")", Path = Target(i), DestPrefix = i.Prefix, Trusted = true });
        }
        return l;
    }

    public static bool IsInstalledHere(AppSetting a, List<AppEntry> local)
    {
        foreach (var n in a.NameStarts)
            if (local.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase) || (n.Length > 4 && x.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))) return true;
        // apps that are not in the Uninstall list (Windows Terminal): their own settings folder exists
        var first = a.Items.FirstOrDefault(); if (first == null) return false;
        try { var d = Path.GetDirectoryName(Target(first)); return d != null && Directory.Exists(d) && a.NameStarts.Length == 0; } catch { return false; }
    }

    public static bool IsRunning(AppSetting a)
    {
        try { foreach (var p in a.Processes) { var l = Process.GetProcessesByName(p); bool any = l.Length > 0; foreach (var x in l) x.Dispose(); if (any) return true; } } catch { }
        return false;
    }

    static readonly Regex SecretRx = new(@"(password|passwd|token|secret|apikey|api_key)\s*=|https?://[^/\s:@]+:[^/\s@]+@", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public static bool HoldsSecret(string file)
    {
        try { var fi = new FileInfo(file); if (fi.Length > 1 << 20) return true; return SecretRx.IsMatch(File.ReadAllText(file)); } catch { return true; }   // unreadable = do not restore
    }
}

public sealed record RestoreStep(AppSetting App, string Source, string Target, bool TargetExists, string? Skip);
public sealed record RestoreResult(int Restored, int Same, int Skipped, int Failed, List<string> Lines);

public static class AppSettingsRestore
{
    static bool Inside(string root, string path)
    {
        try
        {
            var r = Path.GetFullPath(root).TrimEnd('\\') + "\\"; var p = Path.GetFullPath(path);
            return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static bool IsLink(string p) { try { return (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0; } catch { return true; } }

    // Looks in the received folder (what the old laptop sent). Nothing is changed here.
    public static List<RestoreStep> Plan(string received, List<AppEntry> localApps)
    {
        var steps = new List<RestoreStep>();
        foreach (var a in AppSettingsCatalog.All)
        {
            var found = new List<RestoreStep>();
            foreach (var i in a.Items)
            {
                var target = AppSettingsCatalog.Target(i);
                try
                {
                    if (!i.IsDir)
                    {
                        var src = Path.Combine(received, i.Prefix.Replace('/', '\\'), Path.GetFileName(i.Sub));
                        if (!File.Exists(src)) continue;
                        found.Add(Make(a, received, src, target));
                    }
                    else
                    {
                        var dir = Path.Combine(received, i.Prefix.Replace('/', '\\'));
                        if (!Directory.Exists(dir) || IsLink(dir)) continue;
                        int n = 0;
                        foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                        {
                            if (++n > 2000) break;
                            var rel = Path.GetRelativePath(dir, f);
                            if (rel.StartsWith("..") || Path.IsPathRooted(rel)) continue;
                            found.Add(Make(a, received, f, Path.Combine(target, rel)));
                        }
                    }
                }
                catch { }
            }
            if (found.Count == 0) continue;
            string? appSkip = null;
            if (!AppSettingsCatalog.IsInstalledHere(a, localApps)) appSkip = a.Name + " is not installed on this laptop yet. Install it first, then restore again.";
            else if (AppSettingsCatalog.IsRunning(a)) appSkip = a.Name + " is open. Close it, then restore again.";
            foreach (var s in found) steps.Add(appSkip != null && s.Skip == null ? s with { Skip = appSkip } : s);
        }
        return steps;

        static RestoreStep Make(AppSetting a, string received, string src, string target)
        {
            string? skip = null;
            if (!Inside(received, src) || IsLink(src)) skip = "The file is not inside the received folder.";
            else if (Sensitive.IsBlockedFile(src)) skip = "Sign-in or key file (never restored).";
            else if (a.CheckSecrets && AppSettingsCatalog.HoldsSecret(src)) skip = "The file holds a password or token (not restored: copy the parts you need by hand).";
            return new RestoreStep(a, src, target, File.Exists(target), skip);
        }
    }

    // A file that already exists and differs is first copied to <name>.moveit-backup-<time> next to it. Nothing is deleted.
    public static RestoreResult Apply(IEnumerable<RestoreStep> steps)
    {
        int ok = 0, same = 0, skipped = 0, failed = 0; var lines = new List<string>(); var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        foreach (var s in steps)
        {
            if (s.Skip != null) { skipped++; lines.Add($"Skipped  {s.App.Name}: {Path.GetFileName(s.Target)}  ({s.Skip})"); continue; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(s.Target)!);
                if (File.Exists(s.Target))
                {
                    var a = new FileInfo(s.Source); var b = new FileInfo(s.Target);
                    if (a.Length == b.Length && a.Length < (8 << 20) && File.ReadAllBytes(s.Source).AsSpan().SequenceEqual(File.ReadAllBytes(s.Target))) { same++; continue; }
                    File.Copy(s.Target, s.Target + ".moveit-backup-" + stamp, true);
                }
                File.Copy(s.Source, s.Target, true); ok++;
                lines.Add($"Restored {s.App.Name}: {Path.GetFileName(s.Target)}");
            }
            catch (Exception ex) { failed++; lines.Add($"Failed   {s.App.Name}: {Path.GetFileName(s.Target)}  ({ex.Message})"); }
        }
        return new RestoreResult(ok, same, skipped, failed, lines);
    }
}

// ---------- winget: the official source ----------
public enum WgState { Unchecked, Installed, Installable, NoInstaller, NotFound, Unknown }

public static class Winget
{
    // Package ids come from a file the OTHER laptop sent. Only plain ids are ever passed to winget.
    static readonly Regex IdRx = new(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{1,126}$", RegexOptions.Compiled);
    public static bool ValidId(string s) => IdRx.IsMatch(s);

    // apps.json written by "winget export". Only the "winget" source is used; other sources (Microsoft Store ...) are counted, not installed.
    public static List<string> ParseIds(string file, out int otherSources)
    {
        otherSources = 0; var ids = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("Sources", out var srcs)) return ids;
            foreach (var src in srcs.EnumerateArray())
            {
                string name = src.TryGetProperty("SourceDetails", out var sd) && sd.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
                if (!src.TryGetProperty("Packages", out var pk)) continue;
                foreach (var p in pk.EnumerateArray())
                {
                    var id = p.TryGetProperty("PackageIdentifier", out var v) ? v.GetString() ?? "" : "";
                    if (id == "") continue;
                    if (name.Equals("winget", StringComparison.OrdinalIgnoreCase) && ValidId(id)) { if (seen.Add(id)) ids.Add(id); }
                    else otherSources++;
                }
            }
        }
        catch { }
        return ids;
    }

    // apps.json written with --include-versions: id -> version of the OLD laptop. Only plain version strings are kept.
    static readonly Regex VerRx = new(@"^[A-Za-z0-9][A-Za-z0-9._+\-]{0,63}$", RegexOptions.Compiled);
    public static Dictionary<string, string> ParseVersions(string file)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("Sources", out var srcs)) return d;
            foreach (var src in srcs.EnumerateArray())
            {
                if (!src.TryGetProperty("Packages", out var pk)) continue;
                foreach (var p in pk.EnumerateArray())
                {
                    var id = p.TryGetProperty("PackageIdentifier", out var i) ? i.GetString() ?? "" : "";
                    var v = p.TryGetProperty("Version", out var x) ? x.GetString() ?? "" : "";
                    if (ValidId(id) && VerRx.IsMatch(v)) d[id] = v;
                }
            }
        }
        catch { }
        return d;
    }

    /// pure (testable): winget is never asked for its interactive mode (a setup wizard per app) by Move It, in any edition.
    public static bool IsNoninteractive(IEnumerable<string> args) => !args.Any(a => a.Equals("--interactive", StringComparison.OrdinalIgnoreCase) || a == "-i");

    /// The launch policy of the install paths: hidden, no shell (arguments one by one), output read by Move It, never interactive. Does not start anything.
    public static ProcessStartInfo HiddenStart(string exe, IEnumerable<string> args)
    {
        var list = args.ToList();
        if (!IsNoninteractive(list)) throw new ArgumentException("winget is never started in interactive mode.");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in list) psi.ArgumentList.Add(a);
        return psi;
    }

    // code: -1 winget could not start, -2 timeout or cancelled
    public static async Task<(int Code, string Text)> RunAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        if (!StoreEdition.Allows(StoreFeature.WingetInstall) || !StoreEdition.MayRunWinget) return (-1, "");   // Store edition: not before the person agreed
        try
        {
            var psi = HiddenStart("winget", args);
            using var p = Process.Start(psi); if (p == null) return (-1, "");
            p.StandardInput.Close();
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-2, "timeout or cancelled"); }
            return (p.ExitCode, (await o) + (await e));
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    /// pure (testable): the person refused, cancelled or closed the window
    public static bool PersonStopped(int code) => unchecked((uint)code) is 0x8A150041 or 0x8A150042 or 0x8A150046 or 0x8A15010C or 0x800704C7 or 0xC000013A;

    static bool Has(string t, string x) => t.Contains(x, StringComparison.OrdinalIgnoreCase);

    // winget's own exit codes: the same on every Windows language, unlike its messages ("No applicable installer" is translated)
    const int NoApplicableInstaller = unchecked((int)0x8A150010), NoApplicationsFound = unchecked((int)0x8A150014);

    // Is it installed here? If not, does winget have an installer that fits THIS laptop?
    // winget itself leaves out installers for another CPU type or for a newer minimum Windows version, so "no applicable installer" is its answer for this laptop.
    public static async Task<WgState> CheckAsync(string id, CancellationToken ct)
    {
        var l = await RunAsync(new[] { "list", "--id", id, "--exact", "--accept-source-agreements" }, TimeSpan.FromSeconds(45), ct);
        if (l.Code == -1 || l.Code == -2) return WgState.Unknown;
        if (l.Code == 0 && Has(l.Text, id)) return WgState.Installed;   // a match is a table row that holds the package id; "nothing found" never repeats it (and older winget answers 0 for it, in the local language)
        var s = await RunAsync(new[] { "show", "--id", id, "--exact", "--source", "winget", "--accept-source-agreements" }, TimeSpan.FromSeconds(45), ct);
        if (s.Code == 0) return WgState.Installable;
        if (s.Code == NoApplicableInstaller) return WgState.NoInstaller;
        if (s.Code == NoApplicationsFound) return WgState.NotFound;
        if (Has(s.Text, "No applicable installer")) return WgState.NoInstaller;   // only for an older winget that exits with another code (English text)
        if (Has(s.Text, "No package found")) return WgState.NotFound;
        return WgState.Unknown;
    }

    public static string Label(WgState s) => s switch
    {
        WgState.Installed => "Already installed",
        WgState.Installable => "Official installer found",
        WgState.NoInstaller => "Does not fit this laptop (CPU type or Windows version)",
        WgState.NotFound => "Not in winget: use the publisher's website",
        WgState.Unknown => "winget did not answer",
        _ => "Not checked"
    };
}

// ---------- what can NOT move ----------
public sealed record LimitNote(string Title, string Todo);

public static class AppLimits
{
    static readonly (string[] Words, string Title, string Todo)[] ByApp =
    {
        (new[] { "Microsoft Office", "Microsoft 365", "Outlook" }, "Microsoft Office / 365", "Install it again and sign in with your Microsoft account. The licence belongs to the account. Outlook mail profiles are set up again by signing in."),
        (new[] { "Adobe" }, "Adobe apps", "Install from the Adobe Creative Cloud app and sign in. Move your project files yourself (they are in Documents)."),
        (new[] { "Bitwarden", "1Password", "LastPass", "Dashlane", "KeePass", "Keeper" }, "Password manager", "Sign in again. KeePass: copy your .kdbx file by hand (Move It never copies key or password files)."),
        (new[] { "NordVPN", "ExpressVPN", "OpenVPN", "WireGuard", "ProtonVPN", "Surfshark", "Cisco AnyConnect" }, "VPN", "Install again and sign in, or import your VPN profile again. Keys and profiles are never moved."),
        (new[] { "Norton", "McAfee", "Kaspersky", "Avast", "AVG", "Bitdefender", "ESET", "Malwarebytes" }, "Antivirus", "Install again with your licence key or account. Security software is never copied."),
        (new[] { "Steam", "Epic Games", "EA app", "Origin", "Ubisoft", "Battle.net", "GOG" }, "Game launchers", "Sign in again. Games must be downloaded again. Save games from Documents\\My Games and Saved Games are moved if you ticked Games."),
        (new[] { "WhatsApp", "Telegram", "Signal", "Discord", "Slack", "Zoom", "Teams" }, "Chat and meeting apps", "Sign in again. Chat history is kept by the service, not by the app files (WhatsApp / Signal: use the app's own backup)."),
        (new[] { "Docker", "WSL", "Ubuntu" }, "Docker / WSL", "Export by hand: wsl --export <distro> <file>, then wsl --import on the new laptop. Images are pulled again."),
        (new[] { "SQL Server", "MySQL", "PostgreSQL", "MongoDB" }, "Databases", "Make a backup or dump with the database's own tool and restore it on the new laptop. The database files are never copied."),
        (new[] { "NVIDIA", "Intel(R)", "Realtek", "AMD ", "Dell ", "HP ", "Lenovo" }, "Drivers and maker tools", "Never copied. Use Move It: Settings > Auto updater for drivers on the new laptop."),
        (new[] { "Visual Studio", "JetBrains", "IntelliJ", "PyCharm", "Android Studio" }, "Developer tools", "Sign in again for the licence. Extensions come back with settings sync or by hand. Project folders are moved if they are in your user folders."),
    };

    // the note for one app (the first group whose words match its name), or null
    public static LimitNote? NoteFor(AppEntry a)
    {
        foreach (var (words, title, todo) in ByApp)
            if (words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) return new LimitNote(title, todo);
        return null;
    }

    public static List<LimitNote> Build(List<AppEntry> oldApps)
    {
        var l = new List<LimitNote>();
        foreach (var (words, title, todo) in ByApp)
        {
            var hit = oldApps.Where(a => words.Any(w => a.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).Select(a => a.Name).Distinct().Take(3).ToList();
            if (hit.Count > 0) l.Add(new LimitNote(title + ": " + string.Join(", ", hit), todo));
        }
        l.Add(new LimitNote("Saved passwords in browsers and Windows Credential Manager", "They are encrypted for the old laptop and cannot be opened on the new one. Sign in to your browser (sync) or use your password manager."));
        l.Add(new LimitNote("Wi-Fi passwords", "Join your Wi-Fi networks again."));
        l.Add(new LimitNote("Windows licence, Windows Hello PIN / fingerprint, BitLocker keys", "They belong to the old machine. Sign in to Windows with your Microsoft account; set up PIN / fingerprint again. Keep your BitLocker key (account.microsoft.com/devices/recoverykey)."));
        l.Add(new LimitNote("Drivers and printers", "Never copied. Printers: add them again. Drivers: Move It > Settings > Auto updater for drivers."));
        l.Add(new LimitNote("Microsoft Store apps", "Install them again from the Microsoft Store with the same account. Move It installs only apps from winget."));
        l.Add(new LimitNote("Windows settings, services, scheduled tasks, registry changes", "Not copied (Windows itself is never copied). Set them again by hand."));
        return l;
    }

    public static string Text(List<LimitNote> l) => string.Join("\n\n", l.Select(x => "• " + x.Title + "\n  " + x.Todo));
}
