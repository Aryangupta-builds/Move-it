using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace MoveIt;

// Phase 9, second half: adding and removing Move It's firewall rule, in BOTH editions (the Setup installer keeps its own rule; nothing here changes it).
//  - Move It never runs as administrator by itself. The person sees a preview and says yes in Move It; Windows then asks for administrator permission once.
//  - The script runs Windows' own firewall commands (NetSecurity: New-NetFirewallRule, Remove-NetFirewallRule), not netsh, and travels in the command line
//    (-EncodedCommand, see ElevatedPs.cs). Nothing it runs is read from a folder a normal process can write to.
//  - Only checked values reach the script: Move It's own program path (it must be MoveIt.exe) and rule names that Move It itself read and recognised as its own.
//  - The new rule is narrow: inbound, allow, this program only, the private network (public only when the person ticks it), and only addresses of the
//    local subnet. It is never open to the whole internet.
//  - Only Move It's own rules are ever removed (FirewallPlan.IsOwned, checked again inside the script). Nobody else's rule is touched.
//  - "Done" is said only after the firewall was read back and shows the result. An exit code alone is never trusted.
public sealed record FwChangePlan(bool Changes, IReadOnlyList<string> RemoveNames, IReadOnlyList<string> Steps, IReadOnlyList<string> Warnings, string NothingToDo);

public sealed record FirewallResult(bool Ok, string Message, FirewallInfo After);

public static class FirewallChange
{
    public const string RuleName = "Move It (local network)";
    /// rule names that may be passed to the script: letters, digits, space and ( ) _ . - only. No wildcard, quote or control character.
    public static readonly Regex NameRx = new(@"\A[A-Za-z0-9 ()_.\-]{1,64}\z");

    /// pure (testable): the only program a rule may be made for: an absolute local path that ends in MoveIt.exe
    public static bool ValidProgram(string? p)
    {
        if (string.IsNullOrWhiteSpace(p) || p.Length > 259 || p.StartsWith(@"\\")) return false;
        foreach (var c in p) if (char.IsControl(c) || "\"'*?<>|".IndexOf(c) >= 0) return false;
        try { return Path.IsPathRooted(p) && Path.GetPathRoot(p)!.Length >= 3 && string.Equals(Path.GetFileName(p), FirewallPlan.ProgramFile, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static bool Satisfied(FirewallInfo f, string program, bool allowPublic) =>
        FirewallPlan.Status(f, program) == FwStatus.Allowed
        && !f.Rules.Any(FirewallPlan.IsBroad)
        && f.Rules.Any(r => r.Allow && r.Enabled && r.Inbound && FirewallPlan.CoversProfiles(r, allowPublic) && string.Equals(Normal(r.Program), Normal(program), StringComparison.OrdinalIgnoreCase));

    static string Normal(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    /// pure (testable): does a read-back show what was asked? (exactly: allowed for this program, nothing open to everyone)
    public static bool Verify(FirewallInfo after, string program, bool allowPublic) => after.Read && Satisfied(after, program, allowPublic);

    /// pure (testable): what "Allow Move It" would do now. Nothing to do (no administrator question) when Move It is already allowed or the firewall is off.
    public static FwChangePlan PlanAllow(FirewallInfo f, string program, bool allowPublic)
    {
        var none = Array.Empty<string>();
        if (!ValidProgram(program)) return new(false, none, none, none, "Move It could not tell which program to allow. Nothing was changed.");
        if (f.Read && FirewallPlan.Status(f, program) == FwStatus.FirewallOff) return new(false, none, none, none, FirewallPlan.Headline(FwStatus.FirewallOff) + " Nothing was changed.");
        if (f.Read && Satisfied(f, program, allowPublic)) return new(false, none, none, none, "Move It is already allowed on your local network. Nothing was changed.");

        var names = f.Rules.Select(r => r.Name).Where(n => NameRx.IsMatch(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int skipped = f.Rules.Count(r => !NameRx.IsMatch(r.Name));
        int wide = f.Rules.Count(FirewallPlan.IsBroad);
        var steps = new List<string>();
        if (names.Count > 0)
            steps.Add($"Remove the {f.Rules.Count} earlier Move It rule(s)" + (wide > 0 ? " (one of them is open to every address)" : f.Rules.Any(r => !string.Equals(Normal(r.Program), Normal(program), StringComparison.OrdinalIgnoreCase)) ? " (for an earlier copy of the app)" : "") + ". Only rules made by Move It are touched.");
        steps.Add(allowPublic ? "Add one rule: devices on your own local network may reach Move It, on private and public networks. Not open to the internet."
                              : "Add one rule: devices on your own local network may reach Move It, on private networks. Not open to the internet.");
        steps.Add(f.Read ? "Move It reads Windows Firewall back to check that the rule is there." : "Move It will try to read Windows Firewall back to check the rule.");
        var warns = new List<string>();
        if (allowPublic) warns.Add("Public networks (cafés, hotels) are less safe: other people on the same network can reach Move It while it is open.");
        if (!f.Read) warns.Add("Move It could not read Windows Firewall, so it cannot see earlier rules. It only adds its own rule.");
        if (skipped > 0) warns.Add($"{skipped} Move It rule(s) have a name that Move It will not remove by itself. Remove them in Windows Security > Firewall.");
        return new(true, names, steps, warns, "");
    }

    /// pure (testable): the rule names Move It may remove now (read from the firewall, recognised as its own, safe to pass on)
    public static IReadOnlyList<string> RemovableNames(FirewallInfo f) =>
        f.Read ? f.Rules.Select(r => r.Name).Where(n => NameRx.IsMatch(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : Array.Empty<string>();

    public static string ProfileWords(int profiles)
    {
        if (profiles == 0x7FFFFFFF || (profiles & 7) == 7) return "all networks";
        var l = new List<string>(); if ((profiles & 2) != 0) l.Add("private"); if ((profiles & 4) != 0) l.Add("public"); if ((profiles & 1) != 0) l.Add("domain");
        return l.Count == 0 ? "no network" : string.Join(" and ", l) + (l.Count == 1 ? " networks" : " networks");
    }

    /// pure (testable): one line per rule for the firewall page
    public static string RuleLine(FwRuleInfo r) =>
        $"{r.Name}: {(r.Allow ? "allows" : "BLOCKS")} {(r.Inbound ? "incoming" : "outgoing")} on {ProfileWords(r.Profiles)}, " +
        (string.IsNullOrWhiteSpace(r.RemoteAddresses) || r.RemoteAddresses.Trim() == "*" ? "from any address" : "from " + (r.RemoteAddresses.Equals("LocalSubnet", StringComparison.OrdinalIgnoreCase) ? "your local network" : r.RemoteAddresses))
        + (r.Enabled ? "" : " (switched off)") + (string.IsNullOrEmpty(r.Program) ? "" : "\n" + r.Program);

    // ---------- the scripts ----------
    // removes only rules that are Move It's: the group "Move It", or the old name AND a program called MoveIt.exe (the same rule as FirewallPlan.IsOwned)
    static string RemoveBlock(IReadOnlyList<string> names)
    {
        foreach (var n in names) if (!NameRx.IsMatch(n)) throw new ArgumentException("bad rule name");
        var sb = new StringBuilder();
        sb.AppendLine("  $names=@(" + string.Join(",", names.Select(ElevatedPs.Q)) + ")");
        sb.AppendLine("  foreach ($name in $names) {");
        sb.AppendLine("    foreach ($r in @(Get-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue)) {");
        sb.AppendLine("      $own = ($r.Group -ceq '" + FirewallPlan.Group + "')");
        sb.AppendLine("      if (-not $own -and $name -eq '" + FirewallPlan.LegacyName + "') { $app = Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $r; $own = ([IO.Path]::GetFileName([string]$app.Program) -ieq '" + FirewallPlan.ProgramFile + "') }");
        sb.AppendLine("      if ($own) { Remove-NetFirewallRule -InputObject $r }");
        sb.AppendLine("    }");
        sb.AppendLine("  }");
        return sb.ToString();
    }

    /// removes the named Move It rules (if any), then adds the one narrow rule. Nothing else.
    public static string AddScript(string program, bool allowPublic, IReadOnlyList<string> removeNames)
    {
        if (!ValidProgram(program)) throw new ArgumentException("bad program path");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("try {");
        sb.Append(RemoveBlock(removeNames));
        sb.AppendLine("  New-NetFirewallRule -DisplayName " + ElevatedPs.Q(RuleName) + " -Group " + ElevatedPs.Q(FirewallPlan.Group)
            + " -Description 'Lets other devices on your local network reach Move It. Created by Move It.' -Direction Inbound -Action Allow -Program " + ElevatedPs.Q(program)
            + " -Profile " + (allowPublic ? "Private,Public" : "Private") + " -RemoteAddress LocalSubnet -Enabled True | Out-Null");
        sb.AppendLine("  exit 0");
        sb.AppendLine("} catch { exit 1 }");
        return sb.ToString();
    }

    /// removes the named Move It rules and adds nothing
    public static string RemoveScript(IReadOnlyList<string> names)
    {
        if (names.Count == 0) throw new ArgumentException("no rule to remove");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference='Stop'");
        sb.AppendLine("try {");
        sb.Append(RemoveBlock(names));
        sb.AppendLine("  exit 0");
        sb.AppendLine("} catch { exit 1 }");
        return sb.ToString();
    }

    public const string Cancelled = "You did not allow Move It to make the change (the Windows question was cancelled). Nothing was changed.";
    public const string WindowsSaidNo = "Windows did not finish the change. The firewall may be partly changed: open this page again to see the state, or check Windows Security > Firewall.";
    public const string NotConfirmed = "Windows finished, but the firewall does not show the result. Open this page again to see the state. Move It does not report a change that it could not see.";
    public const string NotRead = "Windows accepted the request, but Move It could not read the firewall to check it. Open this page again to see the state.";
    public const string Allowed = "Done. Move It is allowed on your local network.";
    public const string Removed = "Done. Move It's firewall rules are removed. Move It can be blocked until you allow it again.";
}

public static class FirewallRunner
{
    static async Task<(bool Started, int Exit, string Error)> RunElevated(AdminOp op, string script)
    {
        if (!ElevatedPs.Fits(script)) return (false, 0, "The firewall step is too long to start. Nothing was changed.");
        try
        {
            using var p = AdminGate.Start(op, script);
            if (p is null) return (false, 0, "The change could not be started. Nothing was changed.");
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { return (false, 0, "Windows is taking too long. Open this page again later to see the state."); }
            return (true, p.ExitCode, "");
        }
        catch (Win32Exception w) when (w.NativeErrorCode == 1223) { return (false, 0, FirewallChange.Cancelled); }   // the Windows question was cancelled
        catch (Exception) { return (false, 0, "The change could not be started. Nothing was changed."); }
    }

    static async Task<FirewallInfo> ReadBack(Func<FirewallInfo, bool> done)
    {
        FirewallInfo after = await Task.Run(FirewallReader.Read);
        for (int i = 0; i < 5 && !done(after); i++) { await Task.Delay(500); after = await Task.Run(FirewallReader.Read); }
        return after;
    }

    /// Adds Move It's one narrow rule (and removes Move It's earlier rules). No administrator question when nothing has to change.
    public static async Task<FirewallResult> AllowAsync(bool allowPublic)
    {
        var before = await Task.Run(FirewallReader.Read);
        if (!StoreEdition.Allows(StoreFeature.FirewallRule)) return new(false, StoreEdition.Explain(StoreFeature.FirewallRule) + " Nothing was changed.", before);
        string program = Environment.ProcessPath ?? "";
        if (!FirewallChange.ValidProgram(program) || !File.Exists(program)) return new(false, "Move It could not tell which program to allow. Nothing was changed.", before);
        var plan = FirewallChange.PlanAllow(before, program, allowPublic);
        if (!plan.Changes) return new(true, plan.NothingToDo, before);

        var (started, exit, error) = await RunElevated(AdminOp.FirewallAllow, FirewallChange.AddScript(program, allowPublic, plan.RemoveNames));
        if (!started) return new(false, error, before);
        var after = await ReadBack(f => FirewallChange.Verify(f, program, allowPublic));
        if (FirewallChange.Verify(after, program, allowPublic)) return new(true, FirewallChange.Allowed, after);
        if (!after.Read) return new(false, exit == 0 ? FirewallChange.NotRead : FirewallChange.WindowsSaidNo, after);
        return new(false, exit != 0 ? FirewallChange.WindowsSaidNo : FirewallChange.NotConfirmed, after);
    }

    /// Removes ONLY Move It's own rules. Other rules are never listed, passed on or touched.
    public static async Task<FirewallResult> RemoveAsync()
    {
        var before = await Task.Run(FirewallReader.Read);
        if (!StoreEdition.Allows(StoreFeature.FirewallRule)) return new(false, StoreEdition.Explain(StoreFeature.FirewallRule) + " Nothing was changed.", before);
        if (!before.Read) return new(false, "Move It could not read Windows Firewall, so it cannot tell which rules are its own. Nothing was changed.", before);
        if (before.Rules.Count == 0) return new(true, "There is no Move It rule. Nothing was changed.", before);
        var names = FirewallChange.RemovableNames(before);
        if (names.Count == 0) return new(false, "Move It's rules have names that Move It will not remove by itself. Remove them in Windows Security > Firewall. Nothing was changed.", before);

        var (started, exit, error) = await RunElevated(AdminOp.FirewallRemove, FirewallChange.RemoveScript(names));
        if (!started) return new(false, error, before);
        bool Gone(FirewallInfo f) => f.Read && f.Rules.All(r => !FirewallChange.NameRx.IsMatch(r.Name));
        var after = await ReadBack(Gone);
        if (Gone(after)) return new(true, FirewallChange.Removed, after);
        if (!after.Read) return new(false, exit == 0 ? FirewallChange.NotRead : FirewallChange.WindowsSaidNo, after);
        return new(false, exit != 0 ? FirewallChange.WindowsSaidNo : FirewallChange.NotConfirmed, after);
    }
}
