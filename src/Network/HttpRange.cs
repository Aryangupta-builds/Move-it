namespace MoveIt;

// One "bytes=" range, shared by LinkShare and WebShare. False = answer 416.
static class HttpRange
{
    public static bool TryParse(string header, long len, out long start, out long end)
    {
        start = 0; end = len - 1;
        if (!header.StartsWith("bytes=") || header.Contains(',')) return false;
        var p = header[6..].Split('-', 2);
        if (p.Length != 2) return false;
        bool okA = long.TryParse(p[0], out var a), okB = long.TryParse(p[1], out var b);
        // anything that is not a number (or empty) is refused instead of being read as "to the end"
        if ((p[0].Length > 0 && (!okA || a < 0)) || (p[1].Length > 0 && (!okB || b < 0))) return false;
        if (okA) { start = a; if (okB) end = Math.Min(b, len - 1); }
        else if (okB) start = Math.Max(0, len - b);   // "-N" = the last N bytes
        else return false;
        return start < len && start <= end;
    }
}
