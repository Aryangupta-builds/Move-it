namespace MoveIt;

// Transport policy checks for "MoveIt.exe --selftest": mode resolution, plan, race winner, backoff, arm/renew/revoke/expire, wording.
// Pure functions only: no sockets, no files, no clock. ChatTransportPolicy.kt follows the same rules and numbers.
public static partial class SelfTest
{
    public static List<Result> RunTransportPolicy()
    {
        var list = new List<Result>();
        void Run(string name, Action body)
        {
            try { body(); list.Add(new Result(name, true, "OK")); }
            catch (Exception ex) { list.Add(new Result(name, false, ex.GetType().Name + ": " + ex.Message)); }
        }
        Run("Updater trust: an unsigned file is refused, nothing is trusted without a pinned publisher", () =>
        {
            var f = Path.Combine(Path.GetTempPath(), "moveit-selftest-" + Guid.NewGuid().ToString("N") + ".exe");
            File.WriteAllText(f, "not a program");
            try
            {
                Need(Authenticode.Check(f, "CN=Example Publisher, O=Example, C=US") == Authenticode.Verdict.Unsigned, "an unsigned file is refused");
                Need(Authenticode.Check(f, "") == Authenticode.Verdict.NotPinned, "no pinned publisher: nothing is trusted");
                var refused = false;
                try { Authenticode.Require(f, "CN=Example Publisher, O=Example, C=US"); } catch (InvalidOperationException ex) { refused = ex.Message.Contains("not signed"); }
                Need(refused, "Require throws a clear message for an unsigned file");
            }
            finally { try { File.Delete(f); } catch { } }
            Need(Authenticode.SignerMatches("CN=Example Publisher, O=Example, C=US", "cn=example publisher, o=example, c=us"), "the pinned subject matches, ignoring case");
            Need(!Authenticode.SignerMatches("CN=Someone Else", "CN=Example Publisher") && !Authenticode.SignerMatches("CN=Example Publisher", ""), "another publisher or an empty pin never matches");
        });
        return list;
    }
}
