using System.Globalization;
using System.Text;

namespace MoveIt;

// Local Chat, search (Phase 5B). Searches the saved history of one conversation, or of every conversation on this laptop.
// The history is sealed on disk (ChatVault.cs). Nothing is written here: every conversation is read through the existing store (ChatStore.History / ChatGroupStore.History),
// compared in memory, and the hits live only in memory (the page drops them when it closes). No index file, no plain-text copy, no network. The query and the messages are never logged.
// Matching: both texts are normalised to Unicode form C first (so a Hindi or accented letter typed in another form still matches), then compared ignoring case (ordinal).
// Not done: accent-insensitive or ss/ß matching (a culture-aware match cannot give exact highlight positions, so the minimum rule was kept).

/// <summary>One match. [Key] = the conversation ("device ID" or "g:" + group ID), [Ref] = the message inside it (a one-to-one message ID, or "sender/ID" for a group message).</summary>
public sealed record ChatHit(string Key, string Ref, string From, bool Mine, long Time, string Snippet);

public sealed record ChatSearchResult(List<ChatHit> Hits, bool More, bool Locked);

public static class ChatSearch
{
    public const int MaxHits = 200, MaxQuery = 200, Around = 40;

    public static string Nfc(string s)
    {
        try { return s.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return s; }   // text with a broken surrogate cannot be normalised: it is compared as it is
    }

    /// the query as it is searched: trimmed, normalised, at most MaxQuery characters (the page uses the same function to highlight)
    public static string Prepare(string raw)
    {
        var q = Nfc((raw ?? "").Trim());
        return q.Length > MaxQuery ? q[..MaxQuery] : q;
    }

    /// the message reference used to open a message in context
    public static string GroupRef(string from, string id) => from + "/" + id;

    /// where [q] occurs in [text] (both already normalised), without overlaps
    public static List<(int Start, int Length)> Spans(string text, string q)
    {
        var res = new List<(int, int)>();
        if (q.Length == 0) return res;
        int i = 0;
        while (i <= text.Length - q.Length)
        {
            var at = text.IndexOf(q, i, StringComparison.OrdinalIgnoreCase);
            if (at < 0) break;
            res.Add((at, q.Length));
            i = at + q.Length;
        }
        return res;
    }

    static bool Continues(char c)   // a half of a surrogate pair, a combining mark or a joiner: a cut must not fall in front of it
    {
        if (char.IsLowSurrogate(c) || c == '\u200d' || c == '\u200c') return true;
        var cat = CharUnicodeInfo.GetUnicodeCategory(c);
        return cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.SpacingCombiningMark || cat == UnicodeCategory.EnclosingMark;
    }

    /// a short piece of [text] around its first match, on one line
    static string Snippet(string text, int at, int len)
    {
        int s = Math.Max(0, at - Around), e = Math.Min(text.Length, at + len + Around);
        for (int k = 0; k < 8 && s > 0 && s < at && Continues(text[s]); k++) s--;
        for (int k = 0; k < 8 && e < text.Length && e > at + len && Continues(text[e]); k++) e++;
        var t = text.Substring(s, e - s).Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        return (s > 0 ? "…" : "") + t + (e < text.Length ? "…" : "");
    }

    /// Call from a background thread. [only] = one conversation key, or null for all of them. Throws OperationCanceledException when [ct] is cancelled.
    public static ChatSearchResult Run(string rawQuery, string? only, CancellationToken ct)
    {
        var q = Prepare(rawQuery);
        if (q.Length == 0) return new(new(), false, false);
        if (!ChatVault.Available) return new(new(), false, true);   // locked: say so, never show an empty result as if nothing matched

        var hits = new List<ChatHit>();
        bool more = false;
        var keys = new List<string>();
        if (only != null) keys.Add(only);
        else
        {
            keys.AddRange(ChatDevices.All().Where(d => d.Approved).Select(d => d.Id));
            keys.AddRange(ChatGroups.All().Select(g => "g:" + g.Id));
        }
        var mine = ChatId.DeviceId();
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            var local = new List<ChatHit>();
            if (key.StartsWith("g:"))
            {
                foreach (var m in ChatGroupStore.History(key[2..]))
                {
                    ct.ThrowIfCancellationRequested();
                    if (m.View != 0) continue;   // a one-view message is never searched, shown in a result or copied
                    var text = Nfc(m.Text);
                    var sp = Spans(text, q);
                    if (sp.Count == 0) continue;
                    local.Add(new ChatHit(key, GroupRef(m.From, m.Id), m.From, m.From == mine, Math.Min(m.Ts, m.At), Snippet(text, sp[0].Start, sp[0].Length)));
                }
            }
            else
            {
                foreach (var m in ChatStore.History(key))
                {
                    ct.ThrowIfCancellationRequested();
                    if (m.View != 0) continue;   // a one-view message is never searched, shown in a result or copied
                    var text = Nfc(m.Text);
                    var sp = Spans(text, q);
                    if (sp.Count == 0) continue;
                    local.Add(new ChatHit(key, m.Id, m.Mine ? mine : key, m.Mine, m.Ts, Snippet(text, sp[0].Start, sp[0].Length)));
                }
            }
            hits.AddRange(local);
        }
        hits = hits.OrderByDescending(h => h.Time).ToList();
        if (hits.Count > MaxHits) { more = true; hits = hits.Take(MaxHits).ToList(); }   // the newest 200; the page says there are more
        return new(hits, more, false);
    }
}
