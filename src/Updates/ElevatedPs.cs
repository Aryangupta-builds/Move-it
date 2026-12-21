using System.Diagnostics;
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

    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    // single-quoted PowerShell string; refuses control characters so a value can never end the string or the line
    public static string Q(string s)
    {
        foreach (var c in s) if (char.IsControl(c)) throw new ArgumentException("Control character in a value for the elevated script.");
        return "'" + s.Replace("'", "''") + "'";
    }

    public static ProcessStartInfo Start(string script)
    {
        string args = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + Encode(script);   // plain string: ShellExecute (runas) does not use ArgumentList
        if (args.Length > MaxCommandChars) throw new InvalidOperationException("The elevated script is too long.");
        return new ProcessStartInfo("powershell.exe") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, Arguments = args };
    }
}
