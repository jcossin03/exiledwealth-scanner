using System.Text.RegularExpressions;
using static EwCapture.Core.Recognition.GameLines;

namespace EwCapture.Core.Recognition;

/// <summary>
/// Where a map's mod list is, in 1440p window pixels. Its lines all end at <paramref name="Edge"/>, or with
/// <paramref name="Left"/> (the pause menu's list) all start there. They're under the line at <paramref name="Top"/>.
/// </summary>
public sealed record MapListSpot(double Edge, double Top, int X, int Y, int W, int H, bool Left = false);

/// <summary>
/// A map's mod list as read. <paramref name="Unsure"/> says which lines weren't: with any, the list isn't whole.
/// <paramref name="Area"/> is the map's name, or null when it wasn't sure.
/// </summary>
public sealed record MapListRead(string? Area, IReadOnlyList<string> Mods, IReadOnlyList<string> Unsure);

/// <summary>
/// Reads the final mods of the map the player is in, as the game lists them, one per line, in one of two places:
/// with the map overlay (Tab) up, at the top right between the map's details and its objectives, every line ending at the
/// same edge, 9 px from the window's; or, playing with a controller, on the pause menu at the top left under "Map
/// Modifiers", dimmed, every line starting at the same edge. Each line is matched to the game's own texts and counts
/// only when two recognitions agree on it. A line that's unsure or missing is reported, never guessed.
/// The real maps this was made from are in the tests (map-lists.json).
/// </summary>
public sealed class MapList(IEnumerable<string> area)
{
    // At 1440p. Rows are 24.3 px apart; from the last detail to the first mod is 86 to 91, from the last mod to the objectives 47.
    // On the pause menu rows are 26.2 px apart, and the first mod is 33 under the heading.
    const double RowGap = 36, TopGap = 102, BottomGap = 60, HeadingGap = 48;
    /// <summary>The mods end this much right of the map's details, and a line of the list is within <see cref="EdgeSlack"/> of that.</summary>
    const double ModEdge = 10, EdgeSlack = 5;

    /// <summary>More blue than this under the last line is another mod. The shortest there is has several times as much.</summary>
    const int ModInk = 120;

    readonly GameLines _lines = new(area);

    /// <summary>The mod list in the whole window's text, or null when there's none up.</summary>
    public MapListSpot? Find(IReadOnlyList<TextLine> window, int frameWidth) => FindOverlay(window, frameWidth) ?? FindPaused(window, frameWidth);

    MapListSpot? FindOverlay(IReadOnlyList<TextLine> window, int frameWidth)
    {
        if (Level(window) is not { } level || level.Right < frameWidth - 60) return null;
        var edge = level.Right + ModEdge;
        var rows = Rows(window, edge, level.Y);
        if (!rows.Any(r => _lines.Match(r.Text) is not null)) return null;
        // Room on the left for a part of the longest line that this recognition missed.
        int x = (int)Math.Max(0, rows.Min(r => r.X) - 200), y = (int)Math.Max(0, level.Y - 45);
        var bottom = Objectives(window, rows[0].Y) is { } o ? o.Y + o.H + 12 : rows[^1].Y + 90;
        return new(edge, level.Y, x, y, frameWidth - x, (int)bottom - y);
    }

    MapListSpot? FindPaused(IReadOnlyList<TextLine> window, int frameWidth)
    {
        if (window.Where(l => l.X < 100 && l.Y < 100 && Distance(Key(l.Text), "MAPMODIFIERS", 2) <= 2).Cast<TextLine?>().FirstOrDefault() is not { } heading) return null;
        var rows = Rows(window, heading.X, heading.Y, left: true);
        if (!rows.Any(r => _lines.Match(r.Text) is not null)) return null;
        // Room on the right and below for what this recognition missed.
        var last = rows.Last(r => _lines.Match(r.Text) is not null);
        return new(heading.X, heading.Y, 0, 0, (int)Math.Min(frameWidth, rows.Max(r => r.Right) + 200), (int)last.Y + 90, Left: true);
    }

    /// <summary>
    /// The list, from two or more recognitions of the spot. Nothing marks the end of the pause menu's list, so
    /// <paramref name="frame"/> is looked at for mods under the last one read.
    /// </summary>
    public MapListRead Read(MapListSpot spot, IReadOnlyList<IReadOnlyList<TextLine>> passes, Frame? frame = null)
    {
        var slots = new List<List<TextLine>>();
        foreach (var row in passes.SelectMany(p => Rows(p, spot.Edge, spot.Top, spot.Left)).OrderBy(r => r.MidY))
            if (slots.Count > 0 && row.MidY - slots[^1].Average(r => r.MidY) < 11) slots[^1].Add(row); else slots.Add([row]);

        // Under the pause menu's list are the player's minions, whose pictures can pass for a letter or two.
        if (spot.Left) slots.RemoveAll(s => s.All(r => Key(r.Text).Length < 6 && _lines.Match(r.Text) is null));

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
            if (last is null ? spot.Left ? y - spot.Top > HeadingGap : Details(passes, spot, y) is { } d && y - d > TopGap : y - last > RowGap) unsure.Add("a line that couldn't be read");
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
        if (last is { } end && (spot.Left ? frame is not null && ModUnder(frame, spot, end)
            : Median(passes.Select(p => Objectives(p, end)?.Y)) is { } foot && foot - end > BottomGap)) unsure.Add("the end of the list");
        if (mods.Count == 0 && unsure.Count == 0) unsure.Add("the list");
        return new(AreaOf(passes), mods, unsure);
    }

    /// <summary>Whether there's text in the mods' blue where the next line of the pause menu's list would be.</summary>
    static bool ModUnder(Frame f, MapListSpot spot, double last)
    {
        int blue = 0;
        for (int y = (int)last + 24; y < Math.Min(f.Height, last + 46); y++)
            for (int x = (int)spot.Edge - 4; x < Math.Min(f.Width, spot.Edge + 200); x++)
            {
                int i = (y * f.Width + x) * 4;
                if (f.Bgra[i] >= 70 && f.Bgra[i] - Math.Max(f.Bgra[i + 1], f.Bgra[i + 2]) >= 25) blue++;
            }
        return blue > ModInk;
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
        passes.SelectMany(p => p).Where(l => l.Y < above - 11 && Math.Abs(l.Right - (spot.Edge - ModEdge)) < EdgeSlack).Select(l => (double?)l.Y).Max();

    /// <summary>The map's name: the line above its monster level, as two recognitions read it.</summary>
    static string? AreaOf(IReadOnlyList<IReadOnlyList<TextLine>> passes) => Agreed([.. passes.Select(p =>
        Level(p) is { } level && p.Where(l => level.Y - l.Y is > 18 and < 45 && Math.Abs(l.Right - level.Right) < 8).ToList() is [var name]
            && Regex.IsMatch(name.Text.Trim(), @"^[\p{L}][\p{L} ',\-]{1,59}$") ? name.Text.Trim() : null)]);

    /// <summary>One recognition's lines that end (or with <paramref name="left"/>, start) at the list's edge, top to bottom, with the parts of a split one joined.</summary>
    static List<TextLine> Rows(IReadOnlyList<TextLine> lines, double edge, double below, bool left = false)
    {
        var rows = new List<TextLine>();
        if (left)
        {
            foreach (var start in lines.Where(l => l.Y > below + 20 && Math.Abs(l.X - edge) <= EdgeSlack).OrderBy(l => l.Y))
            {
                var row = start;
                while (lines.Where(l => l.X >= row.Right - 2 && l.X - row.Right < 30 && Math.Abs(l.MidY - start.MidY) < 8)
                    .OrderBy(l => l.X).Cast<TextLine?>().FirstOrDefault() is { } part)
                    row = new(row.Text + " " + part.Text, start.X, row.Y, part.Right - start.X, row.H);
                rows.Add(row);
            }
            return rows;
        }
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
