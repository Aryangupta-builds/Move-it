namespace MoveIt;

// Smart Search ranking. Local only, no AI service: exact phrases, then words with synonyms and small typos (SearchText), then the current page.
public enum SearchGroup { Action, Setting, Feature, Help, Trouble }

// ActionId is a key of the approved action list in SearchActions.cs. Typed text is never run as a command.
public sealed record SearchDoc(string Id, SearchGroup Group, string Title, string Caption, string Keywords, string ActionId, string[]? Phrases = null, string Context = "");

public static class SearchEngine
{
    static string Prep(string s) => s.ToLowerInvariant().Replace("back up", "backup").Replace("wi-fi", "wifi");

    static string Key(string s) => string.Join(' ', SearchText.Words(Prep(s)));

    // best first; context = "transfer", "backup", "updater" or "" (the page the person is on)
    public static List<SearchDoc> Rank(string query, IEnumerable<SearchDoc> docs, string context = "", int perGroup = 3)
    {
        var text = Prep(query).Trim();
        if (text.Length < 2) return new();
        var q = SearchText.Parse(text);
        if (q.Hard.Length == 0) return new();
        var typed = Key(text);
        var all = docs.ToList();

        List<(SearchDoc Doc, int Score)> Run(bool loose) => all.Select(d =>
        {
            int score = SearchText.Score(q, SearchText.Words(Prep(d.Title)), SearchText.Words(Prep(d.Caption + " " + d.Keywords)), Array.Empty<string>(), loose);
            foreach (var p in d.Phrases ?? Array.Empty<string>())
            {
                var k = Key(p);
                if (k.Length == 0) continue;
                if (k == typed) score += 100;
                else if ((" " + typed + " ").Contains(" " + k + " ")) score += 40;
            }
            if (score > 0 && context.Length > 0 && d.Context == context) score += 5;
            return (d, score);
        }).Where(x => x.score > 0).OrderByDescending(x => x.score).ToList();

        var hits = Run(false);
        if (hits.Count == 0) hits = Run(true);
        if (hits.Count == 0) return new();
        int floor = hits[0].Score >= 100 ? 10 : hits[0].Score * 2 / 5;   // weak matches beside a strong one are noise
        // the group with the best hit comes first; inside a group, best first
        return hits.Where(x => x.Score >= floor).GroupBy(x => x.Doc.Group)
            .SelectMany(g => g.Take(perGroup).Select(x => x.Doc)).ToList();
    }
}
