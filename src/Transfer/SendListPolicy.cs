using System;
using System.Collections.Generic;
using System.Linq;

namespace MoveIt;

// Which chosen files and folders stay in a send list after a send that reached the end.
public static class SendListPolicy
{
    // badFiles: files this laptop knows were not sent. unknownFailures: files the other device counted as not saved, without naming them.
    public static List<string> Keep(IEnumerable<string> chosen, IReadOnlyCollection<string> badFiles, int unknownFailures)
    {
        var all = chosen.ToList();
        if (unknownFailures > 0) return all;   // nobody can tell which ones, so nothing is thrown away
        return all.Where(c => badFiles.Any(f => Covers(c, f))).ToList();
    }

    // true when the chosen item is this file, or a folder that holds it
    public static bool Covers(string chosen, string file)
    {
        var root = chosen.TrimEnd('\\', '/');
        return file.Equals(root, StringComparison.OrdinalIgnoreCase)
            || (file.Length > root.Length && file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && file[root.Length] is '\\' or '/');
    }
}
