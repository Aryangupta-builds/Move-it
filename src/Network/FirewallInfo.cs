using System.Reflection;

namespace MoveIt;

// Phase 9, first half: what Windows Firewall says about Move It, in BOTH editions. READ ONLY.
//  - Windows' own firewall COM interface (HNetCfg.FwPolicy2) is read directly: no netsh, no external program, no administrator.
//  - Move It's own rules are recognised by a strict rule (FirewallPlan.IsOwned), so a later step can remove ONLY those and never someone else's rule.
//  - The rules are judged against the program that is running now. A Store update moves the program to a new folder, and a rule for the old folder
//    then protects nothing: that case is reported as "old rule", not as "allowed".
// The second half (adding / removing rules through one administrator question) is not in this file; nothing here changes the firewall.
public sealed record FwRuleInfo(string Name, string Grouping, string Program, bool Enabled, bool Allow, bool Inbound, int Profiles, string RemoteAddresses);

public sealed record FirewallInfo(bool Read, bool? DomainOn, bool? PrivateOn, bool? PublicOn, IReadOnlyList<FwRuleInfo> Rules);

public enum FwStatus
{
    Unknown,     // Windows Firewall could not be read
    FirewallOff, // the profiles Move It needs are switched off: no rule is needed
    Allowed,     // an owned, enabled, inbound allow rule for THIS program exists
    OldRule,     // owned rules exist, but only for another program path (for example before a Store update)
    Disabled,    // an owned rule for this program exists but is switched off
    Blocked,     // an owned rule for this program blocks it (Windows lets a block win over an allow)
    NoRule       // nothing of Move It's is there
}

public static class FirewallReader
{
    static object? Get(object o, string name, params object[] args)
    {
        try { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args); } catch { return null; }
    }

    /// Never throws. Read == false means Windows Firewall could not be read (the page says so; it does not guess "no rule").
    public static FirewallInfo Read()
    {
        try
        {
            var t = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (t is null) return new(false, null, null, null, Array.Empty<FwRuleInfo>());
            object pol = Activator.CreateInstance(t)!;
            bool? On(int profile) => Get(pol, "FirewallEnabled", profile) is bool b ? b : null;   // 1 domain, 2 private, 4 public
            var rules = new List<FwRuleInfo>();
            dynamic all = pol; int guard = 0;
            foreach (dynamic r in all.Rules)
            {
                if (++guard > 20000) break;   // a sane upper bound: never loop for ever on a broken answer
                try
                {
                    string name = (string?)r.Name ?? "", group = (string?)r.Grouping ?? "", app = (string?)r.ApplicationName ?? "";
                    if (!FirewallPlan.IsOwned(name, group, app)) continue;   // only Move It's own rules are kept; the rest of the list is never stored
                    rules.Add(new FwRuleInfo(name, group, app, (bool)r.Enabled, (int)r.Action == 1, (int)r.Direction == 1, (int)r.Profiles, (string?)r.RemoteAddresses ?? "*"));
                }
                catch { }
            }
            var d = On(1); var p = On(2); var u = On(4);
            return new(d.HasValue || p.HasValue || u.HasValue, d, p, u, rules);
        }
        catch { return new(false, null, null, null, Array.Empty<FwRuleInfo>()); }
    }
}

// the rules of the firewall page: pure (no Windows calls), so the self-check can run them anywhere
public static class FirewallPlan
{
    /// the group name the second half gives every new Move It rule, so a later removal can find them
    public const string Group = "Move It";
    /// the name the first versions used for their rule
    public const string LegacyName = "MoveIt";
    public const string ProgramFile = "MoveIt.exe";

    /// pure (testable): is this rule Move It's own? Either it carries Move It's group, or it has the old name AND points at a program called MoveIt.exe.
    /// The old name alone is not enough: another product may use a similar name (MOVEit Transfer, for example). Nothing else is ever owned.
    public static bool IsOwned(string name, string grouping, string program) =>
        string.Equals(grouping, Group, StringComparison.Ordinal)
        || (string.Equals(name, LegacyName, StringComparison.OrdinalIgnoreCase) && string.Equals(FileOf(program), ProgramFile, StringComparison.OrdinalIgnoreCase));

    static string FileOf(string path) { try { return Path.GetFileName(path ?? ""); } catch { return ""; } }

    static bool SameProgram(string rule, string current) =>
        current.Length > 0 && string.Equals(NormalPath(rule), NormalPath(current), StringComparison.OrdinalIgnoreCase);

    static string NormalPath(string p) { try { return string.IsNullOrWhiteSpace(p) ? "" : Path.GetFullPath(p.Trim()); } catch { return p ?? ""; } }

    // 1 domain, 2 private, 4 public; 0x7FFFFFFF means all
    const int Domain = 1, Private = 2, Public = 4, AllProfiles = 0x7FFFFFFF;
    static bool Covers(int profiles, int bit) => profiles == AllProfiles || (profiles & bit) != 0;

    /// pure (testable): is the rule's scope private / public networks? `needed` are the profiles Move It must be reachable on (private; public too only when the person allowed it)
    public static bool CoversProfiles(FwRuleInfo r, bool needPublic) => Covers(r.Profiles, Private) && (!needPublic || Covers(r.Profiles, Public));

    /// pure (testable): where does Move It stand now? `program` is the path of the running program (Environment.ProcessPath).
    public static FwStatus Status(FirewallInfo f, string program)
    {
        if (!f.Read) return FwStatus.Unknown;
        // the firewall is off where Move It is used: nothing to allow (a profile that cannot be read counts as on, the safe side)
        if (f.PrivateOn == false && f.PublicOn != true) return FwStatus.FirewallOff;
        var mine = f.Rules.Where(r => r.Inbound && SameProgram(r.Program, program)).ToList();
        if (mine.Any(r => !r.Allow && r.Enabled)) return FwStatus.Blocked;
        if (mine.Any(r => r.Allow && r.Enabled && Covers(r.Profiles, Private))) return FwStatus.Allowed;
        if (mine.Any(r => r.Allow && !r.Enabled)) return FwStatus.Disabled;
        return f.Rules.Count > 0 ? FwStatus.OldRule : FwStatus.NoRule;
    }

    /// pure (testable): does a rule open Move It to everyone instead of the local network? The second half asks for explicit consent before it creates one.
    public static bool IsBroad(FwRuleInfo r) => r.Allow && r.Inbound && r.Enabled
        && (string.IsNullOrWhiteSpace(r.RemoteAddresses) || r.RemoteAddresses.Trim() == "*" || r.RemoteAddresses.Contains("0.0.0.0/0") || r.RemoteAddresses.Contains("::/0"));

    public static string Headline(FwStatus s) => s switch
    {
        FwStatus.Allowed => "Windows Firewall allows Move It on private networks.",
        FwStatus.FirewallOff => "Windows Firewall is off for your network, so no rule is needed.",
        FwStatus.OldRule => "Move It has an old firewall rule for an earlier copy of the app. It does not cover this copy.",
        FwStatus.Disabled => "Move It's firewall rule is switched off.",
        FwStatus.Blocked => "A Move It firewall rule blocks Move It. Windows lets a block win over an allow.",
        FwStatus.NoRule => "No Move It firewall rule found.",
        _ => "Move It could not read Windows Firewall."
    };

    /// pure (testable): the sentence for "Not working? Check why" (it replaces the old netsh answer, same meaning, same plain words)
    public static string DiagLine(FwStatus s) => s switch
    {
        FwStatus.Allowed => "a Move It rule exists.",
        FwStatus.FirewallOff => "Windows Firewall is off for your network, so it is not what blocks the phone.",
        FwStatus.OldRule => "only an old Move It rule is there (for an earlier copy of the app). Allow Move It in Windows Firewall again, or when Windows asks, tap Allow.",
        FwStatus.Disabled => "the Move It rule is switched off. Switch it on in Windows Security > Firewall, or allow Move It again.",
        FwStatus.Blocked => "a rule blocks Move It. Remove that rule in Windows Security > Firewall > Advanced settings.",
        FwStatus.NoRule => "no Move It rule found. Windows asks \"Allow\" the first time; if you pressed Cancel, the phone is blocked. Run the first-time setup firewall step again, or allow Move It in Windows Security > Firewall.",
        _ => "could not check."
    };
}
