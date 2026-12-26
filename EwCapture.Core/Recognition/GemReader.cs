namespace EwCapture.Core.Recognition;

/// <summary>A "Level N" heading on the Gem tab: the rows of its bar on a 1440p frame.</summary>
public sealed record GemHeading(int Top, int Bottom);

/// <summary>
/// What one press saw on the Gem tab: how many of each uncut gem, counted under the headings it vouches for, and the
/// levels it vouches for, low to high: those headings', and any level between two headings next to each other on
/// screen (no heading: none of that level). Unnamed: cells holding a gem no picture fitted (cut gems), left out. Uncut
/// support gems are all filed under "Level 1", each with its own level as a roman numeral, and so are lineage supports:
/// a read that vouches for level 1 has seen every one of them.
/// </summary>
public sealed record GemRead(IReadOnlyList<(string Item, int Count)> Counts, IReadOnlyList<int> Levels, int Unnamed)
{
    public int Low => Levels[0];
    public int High => Levels[^1];

    /// <summary>Levels as runs, low to high: [1, 2, 3, 5, 9, 10] -> "1-3, 5, 9-10".</summary>
    public static string Spans(IEnumerable<int> levels)
    {
        var runs = new List<string>();
        foreach (var l in levels.Distinct().Order())
            if (runs.Count > 0 && runs[^1].Split('-') is var r && int.Parse(r[^1]) == l - 1) runs[^1] = $"{r[0]}-{l}";
            else runs.Add($"{l}");
        return string.Join(", ", runs);
    }
}

/// <summary>
/// Reads the Gem tab, which has no fixed slots: gems are listed under "Level N" headings, 12 to a row, and the list
/// scrolls. One press counts the uncut gems under each heading that's on screen whole (the last one is cut off by the
/// bottom edge unless the list ends above it), named by picture: GGG has one picture per kind (skill, spirit,
/// support) for every level, so the level comes from the heading, read by the caller (Windows OCR, in the exe).
/// Geometry measured on 1.0 captures at 3440x1440 (2026-12-20): headings are 26 px dark bars, a row of cells starts
/// 7 px under one, cells are 60 px on a 64 px pitch from x = 42.
/// <para>
/// A press vouches for each heading on screen whole on its own, and skips one it can't: one whose level wasn't read (or
/// is out of order), or one holding a cell that looks like a gem but not clearly (something drawn over it, such as a
/// voice chat overlay, which hid two gems in the owner's presses). Counting what's left would lower the stored count
/// for that level; skipped, it keeps what the site has. The bottom edge cuts off the last heading, unless the list
/// ends above it, and every one after.
/// </para>
/// </summary>
public sealed class GemReader(LayoutSet layouts, IIconSource icons)
{
    /// <summary>The list's visible rows on a 1440p frame (under the Skill / Support / Uncut buttons, over "n / 500").</summary>
    public const int ListTop = 240, ListBottom = 998;
    const int Left = 42, Pitch = 64, Columns = 12, Cell = 60, RowGap = 7;
    // A heading's bar right of its text: flat and dark across these columns, for this many rows.
    const int BarX0 = 300, BarX1 = 780, MinBar = 18, MaxBar = 34;
    // An uncut gem scored 0.90 to 0.94 on its own picture and at most 0.34 on the others; cut gems and empty cells at
    // most 0.37 on any (2026-12-20). Wide margins: a gem left out is a smaller mistake than one counted as another.
    // Lineage supports, a picture each: a lineage gem scored 0.93 and 0.94 on its own and at most 0.49 on the others;
    // cut gems up to 0.58 on some lineage picture, uncut ones up to 0.61 (owner's presses, 2026-12-20). So the lead is
    // 0.2: an uncut gem's over a lineage picture was down to 0.30.
    public const double MinScore = 0.75, MinLead = 0.2;
    // Under this on every lineage picture, a cell that's no gem's clearly is a cut gem.
    public const double UnsureLineage = 0.65;
    // An uncut gem partly covered scored 0.45 to 0.76 (2026-12-20); a cut gem at most 0.44. From here up, a cell that
    // isn't clearly a gem makes its heading unsure.
    public const double Unsure = 0.5;
    /// <summary>The kind whose level is its numeral, not its heading: all are filed under "Level 1".</summary>
    public const string SupportKind = "Uncut Support Gem";
    const int Size = 40;
    // The level's roman numeral is drawn across the bottom of the picture: left out of the match.
    const double NumeralFrom = 0.62;

    sealed record Picture(string Kind, int[] Pixels, float[] Values);

    // One picture per kind: "Uncut Skill Gem (Level 18)" -> "Uncut Skill Gem". A lineage support ("Arjun's Medal") has
    // no level: it's its own kind, with its own picture.
    readonly (string Kind, string Icon)[] _kinds = (layouts.Gems ?? []).Where(g => g.Icon is not null)
        .Select(g => (Kind: KindOf(g.Item), Icon: g.Icon!)).DistinctBy(k => k.Kind).ToArray();
    readonly HashSet<string> _known = (layouts.Gems ?? []).Select(g => g.Item).ToHashSet(StringComparer.Ordinal);
    Picture?[]? _pictures;
    readonly HashSet<string> _lineage = (layouts.Gems ?? []).Select(g => g.Item).Where(IsLineage).ToHashSet(StringComparer.Ordinal);
    // Matched at the cell's place first, then the best few also a couple of pixels either way.
    const int Refine = 4;

    /// <summary>A gem whose name has no level: a lineage support.</summary>
    public static bool IsLineage(string item) => !item.Contains(" (Level ", StringComparison.Ordinal);

    /// <summary>"Uncut Skill Gem (Level 18)" -> "Uncut Skill Gem".</summary>
    public static string KindOf(string item)
    {
        int i = item.LastIndexOf(" (Level ", StringComparison.Ordinal);
        return i < 0 ? item : item[..i];
    }

    /// <summary>The Gem tab's level headings, top to bottom, or null when the frame doesn't show the Gem tab's list.</summary>
    public IReadOnlyList<GemHeading>? Headings(Frame f)
    {
        if (f.Height != 1440 || f.Width < BarX1 + 1 || _kinds.Length == 0) return null;
        var gray = f.Gray();
        var found = new List<GemHeading>();
        int run = -1;
        for (int y = ListTop; y <= ListBottom + 1; y++)
        {
            bool bar = y <= ListBottom && FlatDark(gray, f.Width, y);
            if (bar && run < 0) run = y;
            if (!bar && run >= 0)
            {
                int h = y - run;
                if (h >= MinBar && h <= MaxBar) found.Add(new GemHeading(run, y - 1));
                run = -1;
            }
        }
        // A heading has a row of cells under it (or the list's edge): the cells' dark dividers on the 64 px pitch.
        // Without that it's some other dark bar, and this isn't the Gem tab.
        if (found.Count == 0 || !found.Any(h => RowTop(h) + Cell <= ListBottom && GridRow(gray, f.Width, RowTop(h)))) return null;
        return found;
    }

    /// <summary>
    /// The gems under the headings it vouches for. levels[i] is heading i's level as the caller read it (null:
    /// unreadable). Null when it vouches for no level at all.
    /// </summary>
    public GemRead? Read(Frame f, IReadOnlyList<GemHeading> headings, IReadOnlyList<int?> levels)
    {
        var gray = f.Gray();
        // A lineage gem whose picture isn't here would pass for a cut gem, and the site would take it as gone: until
        // every one is, lineage gems are left out and the site keeps what it has.
        var pictures = Pictures();
        bool allLineage = !_kinds.Where((k, i) => _lineage.Contains(k.Kind) && pictures[i] is null).Any();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var vouched = new SortedSet<int>();
        int unnamed = 0;
        // Each heading's level if read and in order (levels fall down the list); a misread one is skipped.
        var level = new int?[headings.Count];
        for (int i = 0, previous = int.MaxValue; i < headings.Count; i++)
            if (levels[i] is { } l && l < previous) (level[i], previous) = (l, l);
        int seen = 0; // headings on screen, the cut-off one included: its bar, and so its level, is whole
        for (int i = 0; i < headings.Count; i++)
        {
            seen = i + 1;
            int top = RowTop(headings[i]), end = i + 1 < headings.Count ? headings[i + 1].Top : ListBottom + 1;
            int rows = 0;
            while (top + rows * Pitch + Cell <= end && (i + 1 < headings.Count || GridRow(gray, f.Width, top + rows * Pitch))) rows++;
            // Gems fill a heading's rows left to right, so a last row with an empty cell is its last.
            bool ends = rows > 0 && Enumerable.Range(0, Columns).Any(c => Empty(gray, f.Width, Left + c * Pitch, top + (rows - 1) * Pitch));
            // Whole when the next heading follows, when its last row on screen isn't full, or when there was room for
            // another row and none is drawn (the list ends). Otherwise the bottom edge cuts it, and every heading after.
            bool whole = i + 1 < headings.Count || ends || (rows > 0 && top + rows * Pitch + Cell <= ListBottom);
            if (!whole) break;
            if (level[i] is not { } here) continue;
            var found = new List<string>();
            bool unsure = false;
            int others = 0;
            for (int r = 0; r < rows && !unsure; r++)
                for (int c = 0; c < Columns && !unsure; c++)
                {
                    double x = Left + c * Pitch, y = top + r * Pitch;
                    if (Empty(gray, f.Width, (int)x, (int)y)) continue;
                    var (kind, sure) = Name(f, x, y);
                    if (kind is null) { if (sure) others++; else unsure = true; continue; }
                    if (_lineage.Contains(kind) && !allLineage) { others++; continue; }
                    // A support gem's level is its numeral; a lineage gem has none; the others' is the heading's.
                    int? at = kind == SupportKind ? Numeral(f, (int)x, (int)y) : here;
                    var item = _lineage.Contains(kind) ? kind : at is null ? null : $"{kind} (Level {at})";
                    if (item is null || !_known.Contains(item)) { unsure = true; continue; }
                    found.Add(item);
                }
            if (unsure) continue;
            vouched.Add(here);
            unnamed += others;
            foreach (var item in found) counts[item] = counts.GetValueOrDefault(item) + 1;
        }
        // Between two headings next to each other on screen, both read, the levels with no heading hold none.
        for (int i = 0; i + 1 < seen; i++)
            if (level[i] is { } upper && level[i + 1] is { } lower)
                for (int l = lower + 1; l < upper; l++) vouched.Add(l);
        if (vouched.Count == 0) return null;
        return new GemRead(counts.Select(k => (k.Key, k.Value)).OrderBy(k => k.Key, StringComparer.Ordinal).ToList(), vouched.ToList(), unnamed);
    }

    /// <summary>A heading's text as OCR gives it ("Level 18", any case and spacing) -> 18; null for anything else.</summary>
    public static int? LevelOf(string? text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"^\W*LEVEL\s*(\d{1,2})\W*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n is >= 1 and <= 40 ? n : null;
    }

    static int RowTop(GemHeading h) => h.Bottom + RowGap;

    static bool FlatDark(float[] g, int w, int y)
    {
        double sum = 0, sq = 0;
        int n = BarX1 - BarX0;
        for (int x = BarX0; x < BarX1; x++) { double v = g[y * w + x]; sum += v; sq += v * v; }
        double mean = sum / n, sd = Math.Sqrt(Math.Max(0, sq / n - mean * mean));
        return mean < 25 && sd < 3;
    }

    /// <summary>A row of cells starts at `top`: its dividers (every 64 px) darker than the cells either side.</summary>
    static bool GridRow(float[] g, int w, int top)
    {
        double dividers = 0, cells = 0;
        for (int k = 1; k < Columns; k++)
        {
            int x = Left + k * Pitch;
            for (int y = top + 8; y < top + 52; y++)
            {
                dividers += Math.Min(g[y * w + x], Math.Min(g[y * w + x - 1], g[y * w + x + 1]));
                cells += g[y * w + x - 20] + g[y * w + x + 20];
            }
        }
        int n = (Columns - 1) * 44;
        return dividers / n < 10 && cells / (2 * n) > dividers / n + 6;
    }

    /// <summary>An empty cell is a dark pattern: nothing in its middle brighter than the pattern gets.</summary>
    static bool Empty(float[] g, int w, int x, int y)
    {
        int bright = 0;
        for (int yy = y + 10; yy < y + Cell - 10; yy += 2)
            for (int xx = x + 10; xx < x + Cell - 10; xx += 2)
                if (g[yy * w + xx] > 70) bright++;
        return bright < 8;
    }

    /// <summary>
    /// The kind of uncut gem in the cell at (x, y). Null with Sure: no uncut gem (a cut one). Null and not Sure: it looks
    /// like one, but not clearly.
    /// </summary>
    (string? Kind, bool Sure) Name(Frame f, double x, double y)
    {
        var pictures = Pictures();
        // An uncut picture not downloaded yet can't vouch for anything (a missing lineage one: see Read).
        if (pictures.Length == 0 || _kinds.Where((k, i) => !_lineage.Contains(k.Kind) && pictures[i] is null).Any()) return (null, false);
        var plane = new Plane(f.Width, f.Height, 4, f.Bgra);
        float[] Crop(int dx, int dy)
        {
            var crop = new float[Size * Size * 4];
            plane.ResampleInto(x + dx, y + dy, Cell, Cell, Size, Size, crop, null);
            return crop;
        }
        var centre = Crop(0, 0);
        var scores = pictures.Select(p => p is null ? 0 : Fit(centre, p)).ToArray();
        // The best few at the cell's place, then each of them a couple of pixels either way.
        var best = scores.Select((s, i) => (s, i)).OrderByDescending(r => r.s).Take(Refine).Select(r => r.i).ToArray();
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var crop = Crop(dx, dy);
                foreach (var i in best) scores[i] = Math.Max(scores[i], Fit(crop, pictures[i]!));
            }
        var ranked = scores.Select((s, i) => (Score: s, i)).OrderByDescending(r => r.Score).ToArray();
        double next = ranked.Length > 1 ? ranked[1].Score : 0;
        if (ranked[0].Score >= MinScore && ranked[0].Score - next >= MinLead) return (_kinds[ranked[0].i].Kind, true);
        // Unclear when an uncut picture or a lineage one comes near; each has its own bar (see UnsureLineage).
        bool near = ranked.Any(r => r.Score >= (_lineage.Contains(_kinds[r.i].Kind) ? UnsureLineage : Unsure));
        return (null, !near);
    }

    /// <summary>
    /// The roman numeral the game draws at a gem's bottom right (its level, I to V for support gems), or null. Its
    /// strokes are near white: an I a bar 2 px wide and 13 high, a V about 11 px wide (1.0 at 1440p, 2026-12-20).
    /// </summary>
    static int? Numeral(Frame f, int x, int y)
    {
        const int X0 = 24, X1 = 62, Y0 = 38, Y1 = 60;
        int w = X1 - X0, h = Y1 - Y0;
        var white = new bool[w * h];
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0; xx < w; xx++)
            {
                int s = ((y + Y0 + yy) * f.Width + x + X0 + xx) * 4;
                white[yy * w + xx] = Math.Min(f.Bgra[s], Math.Min(f.Bgra[s + 1], f.Bgra[s + 2])) > 185;
            }
        var strokes = new List<(int X, bool Narrow)>();
        var seen = new bool[w * h];
        var queue = new Queue<int>();
        for (int start = 0; start < white.Length; start++)
        {
            if (!white[start] || seen[start]) continue;
            int minX = w, maxX = -1, minY = h, maxY = -1;
            seen[start] = true; queue.Enqueue(start);
            while (queue.Count > 0)
            {
                int at = queue.Dequeue(), cx = at % w, cy = at / w;
                (minX, maxX, minY, maxY) = (Math.Min(minX, cx), Math.Max(maxX, cx), Math.Min(minY, cy), Math.Max(maxY, cy));
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = cx + dx, ny = cy + dy, n = ny * w + nx;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h || !white[n] || seen[n]) continue;
                        seen[n] = true; queue.Enqueue(n);
                    }
            }
            // Strokes stand most of the numeral's height; specks of light on the gem don't.
            if (maxY - minY + 1 >= 8) strokes.Add((minX, maxX - minX + 1 <= 3));
        }
        var text = string.Concat(strokes.OrderBy(s => s.X).Select(s => s.Narrow ? 'I' : 'V'));
        return text switch { "I" => 1, "II" => 2, "III" => 3, "IV" => 4, "V" => 5, _ => null };
    }

    Picture?[] Pictures()
    {
        _pictures ??= new Picture?[_kinds.Length];
        for (int i = 0; i < _kinds.Length; i++) _pictures[i] ??= Load(_kinds[i].Kind, _kinds[i].Icon);
        return _pictures;
    }

    Picture? Load(string kind, string path)
    {
        if (icons.Get(path) is not { } icon) return null;
        var rgba = new float[Size * Size * 4];
        new Plane(icon.Width, icon.Height, 4, icon.Rgba).ResampleInto(0, 0, icon.Width, icon.Height, Size, Size, rgba, null);
        var pixels = new List<int>();
        for (int yy = 0; yy < (int)(Size * NumeralFrom); yy++)
            for (int xx = 0; xx < Size; xx++)
                if (rgba[(yy * Size + xx) * 4 + 3] > 200) pixels.Add(yy * Size + xx);
        if (pixels.Count < 100) return null;
        var v = new float[pixels.Count * 3];
        for (int k = 0; k < pixels.Count; k++)
            for (int c = 0; c < 3; c++) v[k * 3 + c] = rgba[pixels[k] * 4 + c];
        double mean = v.Average(a => (double)a), len = Math.Sqrt(v.Sum(a => (a - mean) * (a - mean))) + 1e-9;
        for (int i = 0; i < v.Length; i++) v[i] = (float)((v[i] - mean) / len);
        return new Picture(kind, pixels.ToArray(), v);
    }

    static double Fit(float[] crop, Picture p)
    {
        // The frame is BGRA, the picture RGBA. The picture's values are already centred and scaled.
        double sum = 0, sumSq = 0, dot = 0;
        for (int k = 0; k < p.Pixels.Length; k++)
        {
            int at = p.Pixels[k] * 4;
            for (int c = 0; c < 3; c++)
            {
                double v = crop[at + 2 - c];
                sum += v; sumSq += v * v; dot += v * p.Values[k * 3 + c];
            }
        }
        double n = p.Pixels.Length * 3, spread = sumSq - sum * sum / n;
        return spread <= 1e-6 ? 0 : dot / Math.Sqrt(spread);
    }
}
