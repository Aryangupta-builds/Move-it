using System.Threading.Tasks;

namespace MoveIt;

// Checks for "MoveIt.exe --selftest": Store edition gating and the updater's publisher rules (accept and reject cases). No network, no admin.
public static partial class SelfTest
{
    static void StoreAndSignerCheck(string tmp)
    {
        // direct build keeps every feature and never asks here; the Store edition keeps the read-only scans, the global link and the firewall rule
        foreach (var f in Enum.GetValues<StoreFeature>())
        {
            Need(StoreEdition.Allows(f, false), "direct build lost " + f);
            // only the two update channels differ: each edition is updated by exactly one mechanism (GitHub updater or Microsoft Store); every other feature is in both editions
            Need(StoreEdition.Allows(f, true) == (f != StoreFeature.GitHubUpdater), "wrong Store gate for " + f);
            Need(StoreEdition.State(f, false) != FeatureState.NotSupported, "direct state missing for " + f);
            Need(!StoreEdition.NeedsAdmin(f, false, false) && !StoreEdition.NeedsAdmin(f, true, true), "administrator asked when not needed: " + f);
            Need(StoreEdition.Explain(f).Length > 40 && !StoreEdition.Explain(f).Contains("error", StringComparison.OrdinalIgnoreCase), "no friendly explanation for " + f);
        }
        Need(!StoreEdition.WingetMayRun(false) && StoreEdition.WingetMayRun(true), "winget consent rule is wrong");
        // Phase 12: backup safety rules (a backup never copies a backup, a full drive stops the run)
        Need(BackupGuard.Check() == null, BackupGuard.Check() ?? "");
        // Phase 11: the Store edition has no APK file, so the official page is the source; the direct build with the file serves it from the laptop
        Need(AndroidApp.Pick(true) == AndroidApp.Source.LaptopFile && AndroidApp.Pick(false) == AndroidApp.Source.OfficialPage, "the phone app source is wrong (it must be the same in every edition)");
        Need(!AndroidApp.ChoiceText(AndroidApp.Source.OfficialPage).Contains("no internet", StringComparison.OrdinalIgnoreCase), "the page route must not promise \"no internet\"");
        Need(StoreEdition.State(StoreFeature.AndroidApp, true) == FeatureState.Full && StoreEdition.State(StoreFeature.AndroidApp, false) == FeatureState.Full, "Android app gate is wrong");
        // Phase 10: Explorer integration. Share and Organize work fully in both editions; "Send to" is partial in the Store edition (Share target + menu entry) and says so.
        Need(StoreEdition.State(StoreFeature.ExplorerShare, true) == FeatureState.Full && StoreEdition.State(StoreFeature.ExplorerOrganize, true) == FeatureState.Full, "Store Explorer menu gate is wrong");
        Need(StoreEdition.State(StoreFeature.ExplorerSend, true) == FeatureState.Partial && StoreEdition.State(StoreFeature.ExplorerSend, false) == FeatureState.Full, "Send to gate is wrong");
        Need(ExplorerIntegration.Check() == null, ExplorerIntegration.Check() ?? "");
        // Phase 13: the bundled tunnel program starts only when this edition allows it, the file is there and it is the pinned file (fail closed)
        const string h1 = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        Need(GlobalLinkSupport.Evaluate(true, true, h1, h1.ToLowerInvariant(), false) == GlobalLinkStatus.Ready, "the pinned file was refused");
        Need(GlobalLinkSupport.Evaluate(true, true, h1, h1.Replace('0', '1'), false) == GlobalLinkStatus.HashMismatch, "a changed tunnel file was accepted");
        Need(GlobalLinkSupport.Evaluate(true, true, "", h1, false) == GlobalLinkStatus.NotPinned && GlobalLinkSupport.Evaluate(true, true, "UNSET", h1, false) == GlobalLinkStatus.NotPinned, "an unpinned tunnel file was accepted in a release build");
        Need(GlobalLinkSupport.Evaluate(true, false, h1, null, false) == GlobalLinkStatus.NotBundled && GlobalLinkSupport.Evaluate(false, true, h1, h1, false) == GlobalLinkStatus.NotInEdition, "missing file or edition not handled");
        foreach (var gs in Enum.GetValues<GlobalLinkStatus>()) Need((gs == GlobalLinkStatus.Ready) == (GlobalLinkSupport.Reason(gs) == ""), "tunnel reason text is wrong for " + gs);
        // Phase 14: Move It's own Store update (once a day, told once per version, an unknown answer is never "up to date") and the startup rules
        Need(StoreSelfUpdate.Due(DateTime.MinValue, DateTime.Now) && !StoreSelfUpdate.Due(DateTime.Now.AddMinutes(-5), DateTime.Now) && !StoreSelfUpdate.Due(DateTime.Now.Date.AddHours(-1), DateTime.Now.Date.AddHours(1)), "the daily Store update check rule is wrong");
        Need(StoreSelfUpdate.ShouldNotify(StoreUpdateState.Available, "2.0.1.0", "") && !StoreSelfUpdate.ShouldNotify(StoreUpdateState.Available, "2.0.1.0", "2.0.1.0") && !StoreSelfUpdate.ShouldNotify(StoreUpdateState.Unknown, "2.0.1.0", "") && !StoreSelfUpdate.ShouldNotify(StoreUpdateState.UpToDate, "", ""), "update notification rule is wrong");
        Need(!StoreSelfUpdate.Say(StoreUpdateState.Unknown, "", "2.0.0").Contains("latest") && StoreSelfUpdate.Say(StoreUpdateState.UpToDate, "", "2.0.0").Contains("2.0.0"), "an unknown answer was reported as up to date");
        Need(StartupActivation.FromArgs(new[] { "--startup" }) && !StartupActivation.FromArgs(new[] { "--share" }), "startup argument is wrong");
        foreach (var ss in Enum.GetValues<StartupState>()) Need(StartupReg.Explain(ss).Length > 20, "no startup sentence for " + ss);
        Need(!StoreEdition.NeedsAdmin(StoreFeature.FirewallRule, true, false) && !StoreEdition.NeedsAdmin(StoreFeature.GlobalLink, true, false), "administrator list is wrong");
        Need(Plain.Winget(unchecked((int)0x8A150105)).Contains("disk is full") && !Plain.Winget(1).Contains("0x"), "install reasons are not in plain words");
        Need(!Plain.Why(new ArgumentException("Value does not fall within 0x80070057")).Contains("0x"), "a code reached the person");
        // publisher pin: exact match only; an empty pin never matches (fail closed)
        const string pin = "CN=Example Publisher, O=Example, C=US";
        Need(Authenticode.SignerMatches("CN=Example Publisher, O=Example, C=US", pin), "exact subject rejected");
        Need(Authenticode.SignerMatches("  cn=example publisher, o=example, c=us ", pin), "case/space difference rejected");
        Need(!Authenticode.SignerMatches("CN=Someone Else, O=Example, C=US", pin), "other publisher accepted");
        Need(!Authenticode.SignerMatches("CN=Example Publisher, O=Example, C=US, OU=Extra", pin), "longer subject accepted");
        Need(!Authenticode.SignerMatches(null, pin) && !Authenticode.SignerMatches("CN=x", ""), "null subject or empty pin accepted");
        Need(Updater.PinnedFrom("CN=Built", "CN=Source") == "CN=Built", "build-time signer subject did not win");
        Need(Updater.PinnedFrom("  ", "CN=Source") == "CN=Source" && Updater.PinnedFrom(null, " CN=Source ") == "CN=Source", "source signer subject not used as the fallback");
        Need(Updater.PinnedFrom(null, null) == "" && Updater.PinnedFrom("", "") == "", "an unset signer subject must stay empty (fail closed)");
        // an installer without a signature is refused, and with no pinned publisher nothing is trusted
        var exe = Path.Combine(tmp, "unsigned-setup.exe"); File.WriteAllText(exe, "not a signed program");
        Need(Authenticode.Check(exe, pin) == Authenticode.Verdict.Unsigned, "unsigned file was not reported as Unsigned");
        Need(Authenticode.Check(exe, "") == Authenticode.Verdict.NotPinned, "empty pin was not reported as NotPinned");
        bool threw = false; try { Authenticode.Require(exe, pin); } catch (InvalidOperationException) { threw = true; }
        Need(threw, "Authenticode.Require let an unsigned file through");
        // problem report: exception type and our own method names only
        var sum = ProblemReport.Summarize("[2026-01-02 03:04:05] x\r\nSystem.IO.IOException: C:\\Users\\demo\\secret.txt\r\n   at MoveIt.Sender.Run() in C:\\src\\a.cs:line 3\r\n");
        Need(sum == "System.IO.IOException\nat MoveIt.Sender.Run", "problem report summary is wrong or leaks data");
    }
}
