using System.Text.RegularExpressions;
using static EwCapture.Core.Recognition.GameLines;

namespace EwCapture.Core.Recognition;

/// <summary>Where a map's mod list is, in 1440p window pixels, and the right edge its lines end at.</summary>
public sealed record MapListSpot(double Right, int X, int Y, int W, int H);

/// <summary>
/// A map's mod list as read. <paramref name="Unsure"/> says which lines weren't: with any, the list isn't whole.
/// <paramref name="Area"/> is the map's name, or null when it wasn't sure.
/// </summary>
public sealed record MapListRead(string? Area, IReadOnlyList<string> Mods, IReadOnlyList<string> Unsure);

/// <summary>
/// Reads the final mods of the map the player is in, as the game lists them at the top right with the map overlay (Tab)
/// up: the map's name and details, then one mod per line, then the map's objectives. The list has a dark panel behind
/// it and every line ends at the same edge, 9 px from the window's. Each line is matched to the game's own texts and
/// counts only when two recognitions agree on it. A line that's unsure or missing is reported, never guessed.
/// The two real maps this was made from are in the tests (map-lists.json).
/// </summary>
public sealed class MapList(IEnumerable<string> area)
{
    // At 1440p. Rows are 24.3 px apart; from the last detail to the first mod is 86 to 91, from the last mod to the objectives 47.
    const double RowGap = 36, TopGap = 102, BottomGap = 60;
    /// <summary>The mods end this much right of the map's details, and a line of the list is within <see cref="EdgeSlack"/> of that.</summary>
    const double ModEdge = 10, EdgeSlack = 5;

    readonly GameLines _lines = new(area);

    /// <summary>The mod list in the whole window's text, or null when there's none up.</summary>
    public MapListSpot? Find(IReadOnlyList<TextLine> window, int frameWidth)
    {
        if (Level(window) is not { } level || level.Right < frameWidth - 60) return null;
        var edge = level.Right + ModEdge;
        var rows = Rows(window, edge, level.Y);
        if (!rows.Any(r => _lines.Match(r.Text) is not null)) return null;
        // Room on the left for a part of the longest line that this recognition missed.
        int x = (int)Math.Max(0, rows.Min(r => r.X) - 200), y = (int)Math.Max(0, level.Y - 45);
        var bottom = Objectives(window, rows[0].Y) is { } o ? o.Y + o.H + 12 : rows[^1].Y + 90;
        return new(edge, x, y, frameWidth - x, (int)bottom - y);
    }

    /// <summary>The list, from two or more recognitions of the spot.</summary>
    public MapListRead Read(MapListSpot spot, IReadOnlyList<IReadOnlyList<TextLine>> passes)
    {
        var slots = new List<List<TextLine>>();
        foreach (var row in passes.SelectMany(p => Rows(p, spot.Right, spot.Y + 45)).OrderBy(r => r.MidY))
            if (slots.Count > 0 && row.MidY - slots[^1].Average(r => r.MidY) < 11) slots[^1].Add(row); else slots.Add([row]);

        var mods = new List<string>();
        var unsure = new List<string>();
        double? last = null;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var said = slot.Select(r => _lines.Match(r.Text)).ToList();
            // Seen once and nothing the game says: not a line. Were it one, the gap it leaves says so.
            if (slot.Count < 2 && said[0] is null) continue;
            double y = slot.Average(r => r.Y);
            if (last is null ? Details(passes, spot, y) is { } d && y - d > TopGap : y - last > RowGap) unsure.Add("a line that couldn't be read");
            last = y;
            if (Agreed(said) is { } mod) { mods.Add(mod); continue; }
            // Should a long one wrap, it goes on in the next row.
            if (said.All(s => s is null) && i + 1 < slots.Count
                && Agreed([.. slot.SelectMany(a => slots[i + 1].Where(b => SamePass(passes, a, b)).Select(b => _lines.Match(a.Text + " " + b.Text)))]) is { } joined)
            {
                mods.Add(joined);
                last = slots[++i].Average(r => r.Y);
                continue;
            }
            unsure.Add(slot[0].Text);
        }
        if (last is { } end && Median(passes.Select(p => Objectives(p, end)?.Y)) is { } foot && foot - end > BottomGap) unsure.Add("the end of the list");
        if (mods.Count == 0 && unsure.Count == 0) unsure.Add("the list");
        return new(AreaOf(passes), mods, unsure);
    }

    /// <summary>What at least two recognitions said, and more of them than said anything else.</summary>
    static string? Agreed(IReadOnlyList<string?> said)
    {
        var votes = said.OfType<string>().GroupBy(s => s).Select(g => (g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList();
        return votes.Count > 0 && votes[0].Count >= 2 && (votes.Count == 1 || votes[0].Count > votes[1].Count) ? votes[0].Key : null;
    }

    static bool SamePass(IReadOnlyList<IReadOnlyList<TextLine>> passes, TextLine a, TextLine b) =>
        passes.Any(p => p.Any(l => l.MidY == a.MidY && l.Right == a.Right) && p.Any(l => l.MidY == b.MidY && l.Right == b.Right));

    static double? Median(IEnumerable<double?> values) => values.OfType<double>().Order().ToList() is { Count: > 0 } v ? v[v.Count / 2] : null;

    /// <summary>"Monster Level: 80", whose number can come back as letters.</summary>
    static TextLine? Level(IReadOnlyList<TextLine> lines) => lines.Where(l => Distance(Key(l.Text.Split(':')[0]), "MONSTERLEVEL", 1) <= 1)
        .OrderByDescending(l => l.Right).Cast<TextLine?>().FirstOrDefault();

    /// <summary>The "Map Objectives" heading under the list: its J comes back as anything.</summary>
    static TextLine? Objectives(IReadOnlyList<TextLine> lines, double below) => lines.Where(l => l.Y > below && Distance(Key(l.Text), "MAPOBJECTIVES", 3) <= 3)
        .OrderBy(l => l.Y).Cast<TextLine?>().FirstOrDefault();

    /// <summary>Where the last of the map's details above the first mod is ("6 monsters remain", "Map Complete").</summary>
    static double? Details(IReadOnlyList<IReadOnlyList<TextLine>> passes, MapListSpot spot, double above) =>
        passes.SelectMany(p => p).Where(l => l.Y < above - 11 && Math.Abs(l.Right - (spot.Right - ModEdge)) < EdgeSlack).Select(l => (double?)l.Y).Max();

    /// <summary>The map's name: the line above its monster level, as two recognitions read it.</summary>
    static string? AreaOf(IReadOnlyList<IReadOnlyList<TextLine>> passes) => Agreed([.. passes.Select(p =>
        Level(p) is { } level && p.Where(l => level.Y - l.Y is > 18 and < 45 && Math.Abs(l.Right - level.Right) < 8).ToList() is [var name]
            && Regex.IsMatch(name.Text.Trim(), @"^[\p{L}][\p{L} ',\-]{1,59}$") ? name.Text.Trim() : null)]);

    /// <summary>One recognition's lines that end at the list's edge, top to bottom, with the parts of a split one joined.</summary>
    static List<TextLine> Rows(IReadOnlyList<TextLine> lines, double edge, double below)
    {
        var rows = new List<TextLine>();
        foreach (var end in lines.Where(l => l.Y > below + 20 && Math.Abs(l.Right - edge) <= EdgeSlack).OrderBy(l => l.Y))
        {
            var row = end;
            while (lines.Where(l => l.Right <= row.X + 2 && row.X - l.Right < 30 && Math.Abs(l.MidY - end.MidY) < 8)
                .OrderByDescending(l => l.Right).Cast<TextLine?>().FirstOrDefault() is { } part)
                row = new(part.Text + " " + row.Text, part.X, row.Y, end.Right - part.X, row.H);
            rows.Add(row);
        }
        return rows;
    }
}
