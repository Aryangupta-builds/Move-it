using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MoveIt;

// Phase 8: hibernation (hiberfil.sys) on / off, in BOTH editions.
//  - Reading is native and needs no administrator: GetPwrCapabilities (powrprof.dll), two read-only registry values, and the size of hiberfil.sys.
//    No powercfg, no PowerShell.
//  - Changing runs Windows' own powercfg.exe with ONE fixed argument string ("/hibernate on" / "/hibernate off") through the normal Windows
//    administrator question (runas), only after the person pressed a button and confirmed a preview. No script, no value from outside, no registry write.
//  - "Done" is said only after the setting was read back and really is what the person asked for. An exit code alone is never trusted.
public sealed record HibernationInfo(bool Read, bool On, long FileBytes, bool? FastStartup);

public sealed record HibernationResult(bool Ok, string Message, HibernationInfo After);

public static class HibernationReader
{
    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool GetPwrCapabilities(byte[] systemPowerCapabilities);

    // SYSTEM_POWER_CAPABILITIES is about 76 bytes; the buffer is larger on purpose, and only fixed, documented offsets are read: 8 = HiberFilePresent.
    const int CapsBuffer = 256, HiberFilePresentAt = 8;

    /// pure (testable): HiberFilePresent from the raw capabilities buffer, or null when the buffer is missing or too short
    public static bool? CapsFilePresent(byte[]? caps) => caps is { Length: > HiberFilePresentAt } ? caps[HiberFilePresentAt] != 0 : null;

    /// pure (testable): is hibernation on? Windows' own switch first, then the capabilities report, then whether hiberfil.sys exists.
    public static bool IsOn(int? hibernateEnabled, bool? capsFilePresent, long fileBytes) =>
        hibernateEnabled.HasValue ? hibernateEnabled.Value != 0 : capsFilePresent ?? fileBytes > 0;

    static int? ReadDword(string subKey, string name)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = baseKey.OpenSubKey(subKey, false);   // read only
            return k?.GetValue(name) is int v ? v : null;
        }
        catch { return null; }
    }

    /// Never throws. Read == false: Windows reported nothing, so the page says it could not read the setting instead of guessing.
    public static HibernationInfo Read()
    {
        bool? caps = null;
        try { var buf = new byte[CapsBuffer]; if (GetPwrCapabilities(buf)) caps = CapsFilePresent(buf); }
        catch { }
        int? enabled = ReadDword(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
        int? boot = ReadDword(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled");
        long size = CleanHibernation.FileSize();
        bool known = enabled.HasValue || caps.HasValue;
        return new HibernationInfo(known, IsOn(enabled, caps, size), size, boot.HasValue ? boot.Value != 0 : null);
    }
}

// the words of the page: pure, so the self-check can read them without Windows
public static class HibernationPlan
{
    public static string Headline(HibernationInfo i) => !i.Read ? "Hibernation: Move It could not read the setting" : i.On ? "Hibernation is on" : "Hibernation is off";

    public static string FileLine(HibernationInfo i) => i.On
        ? (i.FileBytes > 0 ? $"Hibernation file (hiberfil.sys): {AppInfo.Fmt(i.FileBytes)} on the Windows drive" : "Hibernation file (hiberfil.sys): size not available")
        : "Hibernation file (hiberfil.sys): not on this laptop";

    public static string FastStartupLine(HibernationInfo i) => i.FastStartup switch
    {
        true when i.On => "Fast Startup: on (it uses the hibernation file)",
        true => "Fast Startup: switched on in Windows, but it cannot work while hibernation is off",
        false => "Fast Startup: off",
        _ => "Fast Startup: Windows did not report it"
    };

    // Windows has no reliable "this hardware cannot hibernate" flag while hibernation is off, so Move It does not guess.
    public static string SupportLine(HibernationInfo i) => i.On
        ? "This laptop supports hibernation: it is working now."
        : "Windows decides when you turn it on. If this laptop cannot hibernate, Windows says no and nothing is changed.";

    /// pure (testable): a request is offered only when it would change something
    public static bool CanRequest(bool turnOn, HibernationInfo i) => i.Read && i.On != turnOn;

    public static IReadOnlyList<string> Steps(bool turnOn, HibernationInfo i)
    {
        var s = new List<string>
        {
            turnOn ? "Ask Windows' own power tool (powercfg /hibernate on) to turn hibernation on." : "Ask Windows' own power tool (powercfg /hibernate off) to turn hibernation off."
        };
        s.Add(turnOn ? "Windows reserves a hidden file (hiberfil.sys) on the Windows drive. It takes a share of your memory size in space."
                     : "Windows removes the hidden hibernation file" + (i.FileBytes > 0 ? $" ({AppInfo.Fmt(i.FileBytes)})" : "") + " and gives the space back.");
        s.Add("Move It reads the setting back to check that it really changed.");
        return s;
    }

    public static IReadOnlyList<string> Warnings(bool turnOn, HibernationInfo i)
    {
        var w = new List<string>();
        if (!turnOn)
        {
            w.Add("Hibernate and Fast Startup stop working. Sleep, Restart and Shut down still work.");
            if (i.FastStartup == true) w.Add("Fast Startup is on now: Windows may start a little slower after Shut down.");
        }
        else w.Add("If this laptop or your organisation does not allow hibernation, Windows says no and nothing is changed.");
        return w;
    }

    public static string Done(bool turnOn, HibernationInfo after) => turnOn
        ? "Hibernation is on now." + (after.FileBytes > 0 ? $" Windows reserved {AppInfo.Fmt(after.FileBytes)} for it." : "")
        : "Hibernation is off now. The hibernation file is gone and the space is free.";

    public static string AlreadyThere(bool turnOn) => turnOn ? "Hibernation is already on. Nothing was changed." : "Hibernation is already off. Nothing was changed.";

    public const string Cancelled = "You did not allow Move It to make the change (the Windows question was cancelled). Nothing was changed.";
    public const string WindowsSaidNo = "Windows did not accept the change. This laptop may not support hibernation (some virtual machines, for example), or a setting from your organisation does not allow it. Nothing was changed.";
    public const string NotConfirmed = "Windows finished, but the setting did not change. Restart the laptop and look again. Move It does not report a change that it could not see.";
    public const string NotRead = "Move It could not read the hibernation setting afterwards, so it cannot say if it changed. Open this page again to see the state.";
}

public static class HibernationRunner
{
    /// pure (testable): the ONLY command line that is ever started as administrator. Nothing from outside reaches it.
    public static string Arguments(bool on) => on ? "/hibernate on" : "/hibernate off";

    static string PowerCfg => Path.Combine(Environment.SystemDirectory, "powercfg.exe");   // System32: only administrators can change it

    /// Turns hibernation on or off. Windows asks for administrator permission once, after this call starts (the person already pressed the button).
    public static async Task<HibernationResult> SetAsync(bool on)
    {
        var before = await Task.Run(HibernationReader.Read);
        if (!StoreEdition.Allows(StoreFeature.Hibernation)) return new(false, StoreEdition.Explain(StoreFeature.Hibernation) + " Nothing was changed.", before);
        if (before.Read && before.On == on) return new(true, HibernationPlan.AlreadyThere(on), before);   // nothing to ask Windows for
        if (!File.Exists(PowerCfg)) return new(false, "Windows' power tool was not found on this laptop. Nothing was changed.", before);

        int exit;
        try
        {
            using var p = AdminGate.Start(AdminOp.HibernationSet, PowerCfg, Arguments(on));   // Phase 15: the one door to administrator rights
            if (p is null) return new(false, "The change could not be started. Nothing was changed.", before);
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { return new(false, "Windows is taking too long. Open this page again later to see the state.", before); }
            exit = p.ExitCode;
        }
        catch (Win32Exception w) when (w.NativeErrorCode == 1223) { return new(false, HibernationPlan.Cancelled, before); }   // the Windows question was cancelled
        catch (Exception) { return new(false, "The change could not be started. Nothing was changed.", before); }

        // read the setting back (it can lag a moment): success is what Windows now says, not the exit code
        HibernationInfo after = before;
        for (int i = 0; i < 6; i++)
        {
            after = await Task.Run(HibernationReader.Read);
            if (after.Read && after.On == on) break;
            await Task.Delay(500);
        }
        if (after.Read && after.On == on) return new(true, HibernationPlan.Done(on, after), after);
        if (!after.Read) return new(false, HibernationPlan.NotRead, after);
        return new(false, exit != 0 ? HibernationPlan.WindowsSaidNo : HibernationPlan.NotConfirmed, after);
    }
}
