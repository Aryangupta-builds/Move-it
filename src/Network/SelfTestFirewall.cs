namespace MoveIt;

// Self-check for Phase 9 (firewall): who owns a rule, where Move It stands, what a change would do, the safety of the elevated scripts, the plain words.
// Pure logic, no Windows calls, no administrator: it runs on any PC (MoveIt.exe --selftest).
public static partial class SelfTest
{
    static string? FirewallPhase9Check()
    {
        const string exe = @"C:\Program Files\WindowsApps\MoveIt_2.0.1.0_x64__abc\MoveIt.exe", old = @"C:\Program Files\WindowsApps\MoveIt_2.0.0.0_x64__abc\MoveIt.exe";
        FwRuleInfo R(string program, bool enabled = true, bool allow = true, bool inbound = true, int profiles = 0x7FFFFFFF, string remote = "LocalSubnet", string name = "MoveIt", string group = "")
            => new(name, group, program, enabled, allow, inbound, profiles, remote);
        FirewallInfo F(bool? priv, bool? pub, params FwRuleInfo[] rules) => new(true, true, priv, pub, rules);

        // ---- ownership: only Move It's own rules, never someone else's ----
        if (!FirewallPlan.IsOwned("Move It (local network)", "Move It", exe) || !FirewallPlan.IsOwned("MoveIt", "", exe) || !FirewallPlan.IsOwned("moveit", "", exe.ToLowerInvariant())) return "a Move It rule is not recognised";
        if (FirewallPlan.IsOwned("MoveIt", "", @"C:\Program Files\Other\Transfer.exe")) return "a rule with the old name but another program was taken as Move It's";
        if (FirewallPlan.IsOwned("MOVEit Transfer", "", @"C:\MOVEit\Transfer.exe") || FirewallPlan.IsOwned("Chrome", "Google Chrome", @"C:\chrome.exe") || FirewallPlan.IsOwned("", "", "")) return "someone else's rule was taken as Move It's";
        if (FirewallPlan.IsOwned("Move It", "move it", exe)) return "the group name must match exactly";

        // ---- where Move It stands ----
        if (FirewallPlan.Status(new FirewallInfo(false, null, null, null, Array.Empty<FwRuleInfo>()), exe) != FwStatus.Unknown) return "an unreadable firewall was not reported as unknown";
        if (FirewallPlan.Status(F(true, true), exe) != FwStatus.NoRule) return "no rule was not reported";
        if (FirewallPlan.Status(F(true, true, R(exe)), exe) != FwStatus.Allowed) return "an allow rule for this program was not reported";
        if (FirewallPlan.Status(F(true, true, R(exe.ToLowerInvariant())), exe) != FwStatus.Allowed) return "the program path must be compared without case";
        if (FirewallPlan.Status(F(true, true, R(old)), exe) != FwStatus.OldRule) return "a rule for an earlier copy was reported as allowed";
        if (FirewallPlan.Status(F(true, true, R(exe, enabled: false)), exe) != FwStatus.Disabled) return "a switched-off rule was not reported";
        if (FirewallPlan.Status(F(true, true, R(exe), R(exe, allow: false)), exe) != FwStatus.Blocked) return "a block rule must win over an allow rule";
        if (FirewallPlan.Status(F(true, true, R(exe, inbound: false)), exe) == FwStatus.Allowed) return "an outbound rule was taken as inbound";
        if (FirewallPlan.Status(F(true, true, R(exe, profiles: 4)), exe) == FwStatus.Allowed) return "a public-only rule was taken as private";
        if (FirewallPlan.Status(F(false, false), exe) != FwStatus.FirewallOff) return "a firewall that is off was not reported";
        if (FirewallPlan.Status(F(false, null), exe) != FwStatus.FirewallOff || FirewallPlan.Status(F(null, null, R(exe)), exe) != FwStatus.Allowed) return "an unreadable profile must count as on";
        if (FirewallPlan.Status(F(true, true, R(exe)), "") != FwStatus.OldRule) return "an unknown program path must not be reported as allowed";

        // ---- broad rules and profile scope ----
        if (FirewallPlan.IsBroad(R(exe)) || !FirewallPlan.IsBroad(R(exe, remote: "*")) || !FirewallPlan.IsBroad(R(exe, remote: "")) || FirewallPlan.IsBroad(R(exe, enabled: false, remote: "*")) || FirewallPlan.IsBroad(R(exe, allow: false, remote: "*"))) return "a rule open to everyone is not recognised";
        if (!FirewallPlan.CoversProfiles(R(exe, profiles: 2), false) || FirewallPlan.CoversProfiles(R(exe, profiles: 2), true) || !FirewallPlan.CoversProfiles(R(exe, profiles: 6), true) || FirewallPlan.CoversProfiles(R(exe, profiles: 1), false)) return "the profile scope is wrong";

        // ---- words ----
        foreach (var st in Enum.GetValues<FwStatus>())
        {
            string h = FirewallPlan.Headline(st), d = FirewallPlan.DiagLine(st);
            if (h.Length < 20 || d.Length < 10 || h.Contains("0x") || d.Contains("0x") || h.Contains("error", StringComparison.OrdinalIgnoreCase)) return "a firewall message is not in plain words: " + st;
        }
        if (!FirewallPlan.DiagLine(FwStatus.NoRule).Contains("no Move It rule found") || FirewallPlan.DiagLine(FwStatus.Allowed) != "a Move It rule exists.") return "the check-why sentence changed meaning";

        // ---- Phase 9, second half: the plan ----
        if (!FirewallChange.ValidProgram(exe) || !FirewallChange.ValidProgram(@"D:\Tools\moveit.EXE")) return "a good program path was refused";
        foreach (var badPath in new[] { "", "MoveIt.exe", @"C:\Windows\System32\cmd.exe", @"\\server\share\MoveIt.exe", @"C:\a'b\MoveIt.exe", "C:\\a\"b\\MoveIt.exe", @"C:\a*\MoveIt.exe", "C:\\a\nb\\MoveIt.exe", @"C:\x\MoveIt.exe.bak", @"C:\x\NotMoveIt.exe" })
            if (FirewallChange.ValidProgram(badPath)) return "a bad program path was accepted: " + badPath;
        if (FirewallChange.PlanAllow(F(true, true), "", false).Changes) return "a plan was made without a program";
        var fresh = FirewallChange.PlanAllow(F(true, true), exe, false);
        if (!fresh.Changes || fresh.RemoveNames.Count != 0 || fresh.Steps.Count != 2 || fresh.Warnings.Count != 0) return "a first rule has the wrong plan";
        if (FirewallChange.PlanAllow(F(true, true, R(exe)), exe, false).Changes) return "an allowed Move It was asked to change again (no second rule, no needless administrator question)";
        if (FirewallChange.PlanAllow(F(false, false), exe, false).Changes) return "a firewall that is off must need no rule";
        var wide = FirewallChange.PlanAllow(F(true, true, R(exe, remote: "*")), exe, false);
        if (!wide.Changes || wide.RemoveNames.Count != 1 || !wide.Steps[0].Contains("every address")) return "a rule open to everyone is not replaced";
        var oldRule = FirewallChange.PlanAllow(F(true, true, R(old)), exe, false);
        if (!oldRule.Changes || oldRule.RemoveNames.Count != 1 || !oldRule.Steps[0].Contains("earlier copy")) return "an old rule is not replaced";
        var pubPlan = FirewallChange.PlanAllow(F(true, true, R(exe, profiles: 2)), exe, true);
        if (!pubPlan.Changes || pubPlan.Warnings.Count != 1 || !pubPlan.Steps[^2].Contains("public")) return "the public-network choice is not planned and warned";
        if (FirewallChange.PlanAllow(F(true, true, R(exe, profiles: 6)), exe, true).Changes) return "a rule that already covers public networks was changed again";
        var odd = FirewallChange.PlanAllow(F(true, true, R(old, name: "x';calc;'")), exe, false);
        if (odd.RemoveNames.Count != 0 || odd.Warnings.Count != 1) return "a rule name that is not safe to pass on was passed on";
        var unread = FirewallChange.PlanAllow(new FirewallInfo(false, null, null, null, Array.Empty<FwRuleInfo>()), exe, false);
        if (!unread.Changes || unread.RemoveNames.Count != 0 || unread.Warnings.Count != 1) return "an unreadable firewall must only add Move It's own rule";
        if (FirewallChange.Verify(F(true, true), exe, false) || !FirewallChange.Verify(F(true, true, R(exe)), exe, false) || FirewallChange.Verify(F(true, true, R(exe), R(exe, remote: "*")), exe, false) || FirewallChange.Verify(new FirewallInfo(false, null, null, null, Array.Empty<FwRuleInfo>()), exe, false)) return "the read-back check is wrong";
        if (FirewallChange.Verify(F(true, true, R(exe, profiles: 2)), exe, true) || !FirewallChange.Verify(F(true, true, R(exe, profiles: 6)), exe, true)) return "the read-back check ignores the public choice";
        if (FirewallChange.RemovableNames(new FirewallInfo(false, null, null, null, Array.Empty<FwRuleInfo>())).Count != 0 || FirewallChange.RemovableNames(F(true, true, R(exe), R(old))).Count != 1) return "the removable names are wrong";

        // ---- the scripts ----
        string add = FirewallChange.AddScript(exe, false, new[] { "MoveIt" });
        foreach (var banned in new[] { "netsh", "Disable-", "Set-NetFirewallProfile", "Set-NetFirewallRule", "Remove-NetFirewallRule *", "-RemoteAddress Any", "-Profile Any", "-Profile Public", "-Action Block", "Get-NetFirewallRule |", "Remove-Item" })
            if (add.Contains(banned)) return "the firewall script contains " + banned;
        if (System.Text.RegularExpressions.Regex.Matches(add, "New-NetFirewallRule").Count != 1 || System.Text.RegularExpressions.Regex.Matches(add, "Remove-NetFirewallRule").Count != 1) return "the firewall script must add one rule and remove by owner check only";
        if (!add.Contains("-RemoteAddress LocalSubnet") || !add.Contains("-Profile Private ") || !add.Contains("-Direction Inbound") || !add.Contains("-Action Allow") || !add.Contains("-Group 'Move It'")) return "the firewall rule is not narrow";
        if (!add.Contains("$r.Group -ceq 'Move It'") || !add.Contains("-ieq 'MoveIt.exe'") || !add.Contains("if ($own)")) return "the script no longer checks that a rule is Move It's own before removing it";
        if (!FirewallChange.AddScript(exe, true, Array.Empty<string>()).Contains("-Profile Private,Public ")) return "the public profile is missing when it was asked for";
        if (!FirewallChange.AddScript(exe, false, Array.Empty<string>()).Contains("$names=@()")) return "an empty removal list is not empty";
        string rem = FirewallChange.RemoveScript(new[] { "Move It (local network)" });
        if (rem.Contains("New-NetFirewallRule") || !rem.Contains("Remove-NetFirewallRule")) return "the removal script adds a rule, or removes nothing";
        if (!ElevatedPs.Fits(add) || !ElevatedPs.Fits(rem)) return "a firewall script does not fit in one command line";
        try { FirewallChange.AddScript(@"C:\Windows\System32\cmd.exe", false, Array.Empty<string>()); return "a program other than Move It reached the script"; } catch (ArgumentException) { }
        foreach (var badName in new[] { "", "a*", "a'b", "a;b", "a\nb", "a[b]", new string('x', 65), "a\"b", "a$b" })
        {
            try { FirewallChange.RemoveScript(new[] { badName }); return "a bad rule name reached the removal script: " + badName; } catch (ArgumentException) { }
            if (FirewallChange.NameRx.IsMatch(badName)) return "a bad rule name was accepted: " + badName;
        }
        try { FirewallChange.RemoveScript(Array.Empty<string>()); return "a removal script without a rule was made"; } catch (ArgumentException) { }

        // ---- words ----
        if (!FirewallChange.RuleLine(R(exe)).Contains("your local network") || !FirewallChange.RuleLine(R(exe, remote: "*")).Contains("any address") || !FirewallChange.RuleLine(R(exe, enabled: false, allow: false)).Contains("BLOCKS")) return "a rule line is wrong";
        foreach (var t in new[] { FirewallChange.Cancelled, FirewallChange.WindowsSaidNo, FirewallChange.NotConfirmed, FirewallChange.NotRead, FirewallChange.Allowed, FirewallChange.Removed })
            if (t.Length < 20 || t.Contains("0x") || t.Contains("error", StringComparison.OrdinalIgnoreCase)) return "a firewall message is not in plain words";
        if (!FirewallChange.Cancelled.Contains("Nothing was changed")) return "a cancel message does not say that nothing was changed";

        // ---- gating ----
        if (StoreEdition.State(StoreFeature.FirewallRule, true) != FeatureState.NeedsPermission || !StoreEdition.Allows(StoreFeature.FirewallRule, true)) return "the Store edition must offer the firewall rule with permission";
        if (StoreEdition.NeedsAdmin(StoreFeature.FirewallRule, true, false)) return "the firewall rule must never ask the person to restart Move It as administrator";
        return null;
    }
}
