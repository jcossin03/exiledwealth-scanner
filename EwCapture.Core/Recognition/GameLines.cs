using System.Text.RegularExpressions;

namespace EwCapture.Core.Recognition;

/// <summary>
/// The lines the game can write in one place, and which of them a recognised line is. The game shows them in small
/// capitals, so upper and lower case are lost and a letter can slip: only the numbers come from the recognition.
/// </summary>
sealed partial class GameLines
{
    readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);

    public GameLines(IEnumerable<string> lines)
    {
        // Some have a number of their own: "up to 100%", "contain 1 Vaal Relic".
        foreach (var l in lines) _texts.TryAdd(Key(Number().Replace(l, "#")), l);
    }

    [GeneratedRegex(@"[+-]?\s?\d+(?:\.\d+)?")] internal static partial Regex Number();
    [GeneratedRegex(@"#|\d+(?:\.\d+)?")] internal static partial Regex Slot();
    // "17%" often comes back as "170/0": a percent sign read as a nought, a slash and a nought.
    [GeneratedRegex(@"(?<=\d)\s?[0O]\s?/\s?[0O](?![0-9])")] internal static partial Regex BrokenPercent();

    internal static string Clean(string s) => BrokenPercent().Replace(s.ToUpperInvariant().Replace('–', '-').Replace('—', '-'), "%");

    /// <summary>Letters, "%" and "#" only: what's compared. Spaces go too, as recognition splits and joins words.</summary>
    internal static string Key(string s) => new([.. s.ToUpperInvariant().Where(c => char.IsAsciiLetterUpper(c) || c is '%' or '#')]);

    /// <summary>The line as the game words it, with the numbers read; null when no text of the game's is surely it.</summary>
    public string? Match(string raw)
    {
        var s = Clean(raw);
        var numbers = Number().Matches(s).Select(m => m.Value.Replace(" ", "")).ToList();
        var key = Key(Number().Replace(s, "#"));
        if (key.Length < 5) return null;
        if (!_texts.TryGetValue(key, out var text))
        {
            // A slipped letter or two in a long line is fine, as long as nothing else the game says is as close.
            int allowed = Math.Max(1, key.Length / 14), best = allowed + 1, next = best + 2;
            foreach (var (k, t) in _texts)
            {
                if (k.Count(c => c == '#') != numbers.Count) continue;
                int d = Distance(key, k, next);
                if (d < best) (next, best, text) = (text is null ? next : best, d, t); else if (d < next) next = d;
            }
            if (text is null || best > allowed || next <= best + 1) return null;
        }
        var slots = Slot().Matches(text);
        if (slots.Count != numbers.Count) return null;
        var o = new System.Text.StringBuilder();
        int from = 0;
        for (int n = 0; n < slots.Count; n++)
        {
            var v = numbers[n].TrimStart('+');
            if (slots[n].Value != "#" && slots[n].Value != v) return null; // the game's own number, misread
            o.Append(text, from, slots[n].Index - from);
            // Where the game always writes a sign, a number without one has it misread: "+35%" comes back as "435%".
            if (o.Length > 0 && o[^1] == '+' && numbers[n][0] is not ('+' or '-')) return null;
            if (v[0] == '-' && o.Length > 0 && o[^1] == '+') o.Length--;
            o.Append(v);
            from = slots[n].Index + slots[n].Length;
        }
        return o.Append(text, from, text.Length - from).ToString();
    }

    /// <summary>Edits between two strings, or more than <paramref name="limit"/> as soon as it's known to be.</summary>
    internal static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit) return limit + 1;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            int low = i;
            for (int j = 1; j <= b.Length; j++)
            {
                cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                low = Math.Min(low, cur[j]);
            }
            if (low > limit) return limit + 1;
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
