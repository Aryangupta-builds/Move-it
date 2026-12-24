namespace MoveIt;

// Self-check for Phase 8 (hibernation): the reader's pure helpers, the page words, the one command line that may run as administrator, the Store gate.
// Pure logic, no Windows calls, no administrator: it runs on any PC (MoveIt.exe --selftest).
public static partial class SelfTest
{
    static string? HibernationPhase8Check()
    {
        const long G = 1L << 30;
        // ---- reading ----
        if (HibernationReader.CapsFilePresent(null) != null || HibernationReader.CapsFilePresent(new byte[8]) != null) return "a missing or short capabilities buffer was read";
        var caps = new byte[76]; caps[8] = 1;
        if (HibernationReader.CapsFilePresent(caps) != true || HibernationReader.CapsFilePresent(new byte[76]) != false) return "HiberFilePresent is read from the wrong place";
        if (!HibernationReader.IsOn(1, false, 0) || HibernationReader.IsOn(0, true, 5 * G)) return "Windows' own switch must decide first";
        if (!HibernationReader.IsOn(null, true, 0) || HibernationReader.IsOn(null, false, 5 * G)) return "the capabilities report must decide when the switch is unknown";
        if (!HibernationReader.IsOn(null, null, 5 * G) || HibernationReader.IsOn(null, null, 0)) return "the file must decide when nothing else is known";

        // ---- the words ----
        var on = new HibernationInfo(true, true, 6 * G, true); var off = new HibernationInfo(true, false, 0, true); var unknown = new HibernationInfo(false, false, 0, null);
        if (HibernationPlan.Headline(on) != "Hibernation is on" || HibernationPlan.Headline(off) != "Hibernation is off" || !HibernationPlan.Headline(unknown).Contains("could not read")) return "the headline is wrong";
        if (!HibernationPlan.FileLine(on).Contains("GB") || HibernationPlan.FileLine(off).Contains("GB")) return "the file line is wrong";
        if (!HibernationPlan.FastStartupLine(off).Contains("cannot work") || !HibernationPlan.FastStartupLine(on).Contains("uses the hibernation file") || !HibernationPlan.FastStartupLine(unknown).Contains("did not report")) return "the Fast Startup line is wrong";
        if (!HibernationPlan.CanRequest(false, on) || HibernationPlan.CanRequest(true, on) || !HibernationPlan.CanRequest(true, off) || HibernationPlan.CanRequest(true, unknown) || HibernationPlan.CanRequest(false, unknown)) return "a change is offered when it would do nothing, or when the state is unknown";
        if (HibernationPlan.Steps(false, on).Count != 3 || !HibernationPlan.Steps(false, on)[0].Contains("/hibernate off") || !HibernationPlan.Steps(true, off)[0].Contains("/hibernate on")) return "the preview is wrong";
        if (HibernationPlan.Warnings(false, on).Count != 2 || HibernationPlan.Warnings(false, new HibernationInfo(true, true, G, false)).Count != 1) return "the warnings are wrong";
        foreach (var t in new[] { HibernationPlan.Cancelled, HibernationPlan.WindowsSaidNo, HibernationPlan.NotConfirmed, HibernationPlan.NotRead, HibernationPlan.AlreadyThere(true), HibernationPlan.Done(true, on), HibernationPlan.Done(false, off) })
            if (t.Length < 20 || t.Contains("0x") || t.Contains("error", StringComparison.OrdinalIgnoreCase)) return "a hibernation message is not in plain words";
        if (!HibernationPlan.WindowsSaidNo.Contains("Nothing was changed") || !HibernationPlan.Cancelled.Contains("Nothing was changed")) return "a failure message does not say that nothing was changed";

        // ---- the only thing that runs as administrator ----
        if (HibernationRunner.Arguments(true) != "/hibernate on" || HibernationRunner.Arguments(false) != "/hibernate off") return "the powercfg command line changed";

        // ---- gating ----
        if (StoreEdition.State(StoreFeature.Hibernation, true) != FeatureState.NeedsPermission || !StoreEdition.Allows(StoreFeature.Hibernation, true)) return "the Store edition must offer hibernation with permission";
        if (StoreEdition.NeedsAdmin(StoreFeature.Hibernation, true, false)) return "hibernation must never ask the person to restart Move It as administrator";
        return null;
    }
}
