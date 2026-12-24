using System;
using System.IO;
using System.Net.Sockets;

namespace MoveIt;

// What went wrong, in everyday words: what happened and what to try. Codes are never shown to the person. Works without internet.
public static class Plain
{
    // codes from winget's own list (winget-cli, returnCodes.md)
    public static string Winget(int code) => unchecked((uint)code) switch
    {
        0x8A150008 or 0x8A150086 => "The download did not finish. Check your internet and try again.",
        0x8A150010 or 0x8A150113 => "This app has no version that fits this laptop.",
        0x8A150011 or 0x8A15002D or 0x8A150060 => "The downloaded file did not pass the safety check, so it was not installed. Try again later, or get it from the maker's website.",
        0x8A150014 => "This app was not found in the Windows app list. Get it from the maker's website.",
        0x8A150019 => "This app needs administrator permission. Run Move It as administrator and try again.",
        0x8A15001B or 0x8A15001C or 0x8A15003A or 0x8A15010F => "A rule set on this laptop (often by a school or office) does not allow this install.",
        0x8A150056 => "This app cannot be installed while Move It runs as administrator. Open Move It normally and try again.",
        0x8A150061 or 0x8A15010D or 0x8A15010E => "This app is already on this laptop, so nothing was changed.",
        0x8A150101 or 0x8A150103 or 0x8A150111 => "The app, or one of its files, is open. Close it and try again.",
        0x8A150102 => "Another install is running. Wait for it to finish, then try again.",
        0x8A150104 or 0x8A150110 => "Something this app needs could not be installed first. Get it from the maker's website.",
        0x8A150105 => "The disk is full. Free some space and try again.",
        0x8A150106 => "This laptop ran short of memory. Close other apps and try again.",
        0x8A150107 => "There is no internet connection. Connect and try again.",
        0x8A150109 or 0x8A15010B => "Restart the laptop to finish installing this app.",
        0x8A15010A => "Restart the laptop, then try this app again.",
        0x8A15010C or 0x800704C7 => "The install was cancelled, or permission was not given.",
        0x8A150041 or 0x8A150046 => "The terms were not accepted, so nothing was installed.",
        0x8A150042 or 0xC000013A => "The install window was closed before it finished.",
        _ => "The app's own installer stopped before finishing. Try again, or install it from the maker's website."
    };

    public static string Why(Exception e)
    {
        if (e is SocketException || e.InnerException is SocketException)
            return "The connection to the other device broke. Check that both are on the same network and Move It is still open there.";
        if (e is UnauthorizedAccessException) return "Windows did not allow access to that file or folder. Choose another place.";
        if (e is PathTooLongException) return "The folder name is too long. Choose a folder closer to the drive.";
        if (e is FileNotFoundException or DirectoryNotFoundException) return "A file or folder was moved or deleted.";
        if (e is OutOfMemoryException) return "This laptop ran short of memory. Close other apps and try again.";
        if (e is EndOfStreamException) return "The connection closed too early. Try again.";
        if (e is TimeoutException) return "It took too long. Check the connection and try again.";
        if (e is System.ComponentModel.Win32Exception) return "Windows could not start that step. It may need permission.";
        if (e is System.Net.Http.HttpRequestException) return "The internet did not answer. Check your connection and try again.";
        if (e is IOException)
        {
            int c = e.HResult & 0xFFFF;
            if (c is 0x70 or 0x27) return "The disk is full. Free some space and try again.";
            if (c is 0x20 or 0x21) return "A file is open in another app. Close it and try again.";
        }
        // Move It's own messages are already written for people
        bool ours = e.GetType() == typeof(Exception) || e.GetType() == typeof(InvalidOperationException) || e is RemoteCancelledException or ChatVaultLockedException or CzDataException or InvalidDataException
            || (e.GetType() == typeof(IOException) && e.HResult == unchecked((int)0x80131620));
        if (ours && e.Message.Length < 300 && !e.Message.Contains('\\') && !e.Message.Contains("0x")) return e.Message;
        return "Something unexpected stopped this. Close Move It, open it again and try once more.";
    }
}
