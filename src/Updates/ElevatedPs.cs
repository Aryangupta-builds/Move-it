﻿using System.Diagnostics;
using System.Text;

namespace MoveIt;

// Starts an elevated (runas) PowerShell with the script handed over as -EncodedCommand.
// Earlier versions wrote a .ps1 into %TEMP% and ran that as administrator. %TEMP% belongs to the user, so any process of the same user
// could swap the file between "write" and "run" and get administrator rights. With -EncodedCommand the script travels in the command line
// and nothing the elevated process executes is read from a folder a normal process can write to.
internal static class ElevatedPs
{
    // ShellExecute hands the command line to Windows as one string (limit about 32 000 characters). Our scripts are far below that.
    const int MaxCommandChars = 30000;

    // Phase 15: the full path inside System32 (only administrators can change it). A bare "powershell.exe" is looked for by Windows in several folders,
    // and a program started as administrator must never be found by a search.
    public static string PowerShellPath => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    // Only AdminGate.Start (AdminGate.cs) starts this: every administrator step goes through that one door.
    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    // single-quoted PowerShell string; refuses control characters so a value can never end the string or the line.
    // PowerShell treats the curly single quotes (U+2018, U+2019, U+201A, U+201B) like the plain one, so a folder such as "O’Neil" would end the
    // string early: every one of the four is doubled, the same way the plain quote is.
    public static string Q(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('\'');
        foreach (var c in s)
        {
            if (char.IsControl(c)) throw new ArgumentException("Control character in a value for the elevated script.");
            sb.Append(c);
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    const string Prefix = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand ";

    /// pure (testable): does this script fit in one command line? Start() refuses a script that does not.
    public static bool Fits(string script) => (Prefix + Encode(script)).Length <= MaxCommandChars;

    public static ProcessStartInfo Start(string script)
    {
        string args = Prefix + Encode(script);   // plain string: ShellExecute (runas) does not use ArgumentList
        if (args.Length > MaxCommandChars) throw new InvalidOperationException("The elevated script is too long.");
        return new ProcessStartInfo(PowerShellPath) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, Arguments = args };
    }
}
