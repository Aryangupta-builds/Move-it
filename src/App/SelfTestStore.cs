using System.Threading.Tasks;

namespace MoveIt;

// Checks for "MoveIt.exe --selftest": Store edition gating and the updater's publisher rules (accept and reject cases). No network, no admin.
public static partial class SelfTest
{
    static void StoreAndSignerCheck(string tmp)
    {
        // direct build keeps every feature; the Store edition leaves out every listed one, each with an explanation
        foreach (var f in Enum.GetValues<StoreFeature>())
        {
            Need(StoreEdition.Allows(f, false), "direct build lost " + f);
            Need(!StoreEdition.Allows(f, true), "Store edition still allows " + f);
            Need(StoreEdition.Explain(f).Length > 40 && !StoreEdition.Explain(f).Contains("error", StringComparison.OrdinalIgnoreCase), "no friendly explanation for " + f);
        }
        // publisher pin: exact match only; an empty pin never matches (fail closed)
        const string pin = "CN=Example Publisher, O=Example, C=US";
        Need(Authenticode.SignerMatches("CN=Example Publisher, O=Example, C=US", pin), "exact subject rejected");
        Need(Authenticode.SignerMatches("  cn=example publisher, o=example, c=us ", pin), "case/space difference rejected");
        Need(!Authenticode.SignerMatches("CN=Someone Else, O=Example, C=US", pin), "other publisher accepted");
        Need(!Authenticode.SignerMatches("CN=Example Publisher, O=Example, C=US, OU=Extra", pin), "longer subject accepted");
        Need(!Authenticode.SignerMatches(null, pin) && !Authenticode.SignerMatches("CN=x", ""), "null subject or empty pin accepted");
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
