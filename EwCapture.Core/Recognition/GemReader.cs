namespace EwCapture.Core.Recognition;

/// <summary>A "Level N" heading on the Gem tab: the rows of its bar on a 1440p frame.</summary>
public sealed record GemHeading(int Top, int Bottom);

/// <summary>
/// What one press saw on the Gem tab: how many of each uncut gem, counted under the headings it saw whole, and the
/// levels those headings span (Low to High; a level between them with no heading holds none). Unnamed: cells holding
/// a gem no uncut picture fitted (cut gems), left out. Uncut support gems are all filed under "Level 1", each with its
/// own level as a roman numeral: a read whose range reaches level 1 has seen every one of them.
/// </summary>
public sealed record GemRead(IReadOnlyList<(string Item, int Count)> Counts, int Low, int High, int Unnamed);

/// <summary>
/// Reads the Gem tab, which has no fixed slots: gems are listed under "Level N" headings, 12 to a row, and the list
/// scrolls. One press counts the uncut gems under each heading that's on screen whole (the last one is cut off by the
/// bottom edge unless the list ends above it), named by picture: GGG has one picture per kind (skill, spirit,
/// support) for every level, so the level comes from the heading, read by the caller (Windows OCR, in the exe).
/// Geometry measured on 1.0 captures at 3440x1440 (2026-12-20): headings are 26 px dark bars, a row of cells starts
/// 7 px under one, cells are 60 px on a 64 px pitch from x = 42.
/// <para>
/// A press vouches for the headings from the top down and stops at the first it can't: one cut off by the bottom edge,
/// one whose level wasn't read, or one holding a cell that looks like an uncut gem but not clearly (something drawn
/// over it, such as a voice chat overlay, which hid two gems in the owner's presses). Counting what's left would lower
/// the stored count for that level.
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
    public const double MinScore = 0.75, MinLead = 0.3;
    // An uncut gem partly covered scored 0.45 to 0.76 (2026-12-20); a cut gem at most 0.44. From here up, a cell that
    // isn't clearly a gem makes its heading unsure.
    public const double Unsure = 0.5;
    /// <summary>The kind whose level is its numeral, not its heading: all are filed under "Level 1".</summary>
    public const string SupportKind = "Uncut Support Gem";
    const int Size = 40;
    // The level's roman numeral is drawn across the bottom of the picture: left out of the match.
    const double NumeralFrom = 0.62;

    sealed record Picture(string Kind, int[] Pixels, float[] Values);

    // One picture per kind: "Uncut Skill Gem (Level 18)" -> "Uncut Skill Gem".
    readonly (string Kind, string Icon)[] _kinds = (layouts.Gems ?? []).Where(g => g.Icon is not null)
        .Select(g => (Kind: KindOf(g.Item), Icon: g.Icon!)).DistinctBy(k => k.Kind).ToArray();
    readonly HashSet<string> _known = (layouts.Gems ?? []).Select(g => g.Item).ToHashSet(StringComparer.Ordinal);
    Picture?[]? _pictures;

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
    /// The uncut gems under the headings seen whole. levels[i] is heading i's level as the caller read it (null:
    /// unreadable). Null when no heading was seen whole with a level, so nothing can be said about any level.
    /// </summary>
    public GemRead? Read(Frame f, IReadOnlyList<GemHeading> headings, IReadOnlyList<int?> levels)
    {
        var gray = f.Gray();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int unnamed = 0, low = int.MaxValue, high = int.MinValue;
        int? previous = null;
        for (int i = 0; i < headings.Count; i++)
        {
            int top = RowTop(headings[i]), end = i + 1 < headings.Count ? headings[i + 1].Top : ListBottom + 1;
            int rows = 0;
            while (top + rows * Pitch + Cell <= end && (i + 1 < headings.Count || GridRow(gray, f.Width, top + rows * Pitch))) rows++;
            // Gems fill a heading's rows left to right, so a last row with an empty cell is its last.
            bool ends = rows > 0 && Enumerable.Range(0, Columns).Any(c => Empty(gray, f.Width, Left + c * Pitch, top + (rows - 1) * Pitch));
            // Whole when the next heading follows, when its last row on screen isn't full, or when there was room for
            // another row and none is drawn (the list ends). Otherwise the bottom edge cuts it, and every heading after.
            bool whole = i + 1 < headings.Count || ends || (rows > 0 && top + rows * Pitch + Cell <= ListBottom);
            if (!whole) break;
            // A level the caller couldn't read, or one out of order, ends what this press can vouch for.
            if (levels[i] is not { } level || (previous is { } p && level >= p)) break;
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
                    // A support gem's level is its numeral; the others' is the heading's.
                    int? at = kind == SupportKind ? Numeral(f, (int)x, (int)y) : level;
                    var item = at is null ? null : $"{kind} (Level {at})";
                    if (item is null || !_known.Contains(item)) { unsure = true; continue; }
                    found.Add(item);
                }
            if (unsure) break;
            previous = level;
            (low, high) = (Math.Min(low, level), Math.Max(high, level));
            unnamed += others;
            foreach (var item in found) counts[item] = counts.GetValueOrDefault(item) + 1;
        }
        if (low > high) return null;
        return new GemRead(counts.Select(k => (k.Key, k.Value)).OrderBy(k => k.Key, StringComparer.Ordinal).ToList(), low, high, unnamed);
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
        var scores = new double[pictures.Length];
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                var crop = new float[Size * Size * 4];
                new Plane(f.Width, f.Height, 4, f.Bgra).ResampleInto(x + dx, y + dy, Cell, Cell, Size, Size, crop, null);
                for (int i = 0; i < pictures.Length; i++)
                    if (pictures[i] is { } p) scores[i] = Math.Max(scores[i], Fit(crop, p));
            }
        var ranked = scores.Select((s, i) => (Score: s, i)).OrderByDescending(r => r.Score).ToArray();
        // A picture not downloaded yet can't vouch for anything.
        if (ranked.Length == 0 || pictures.Contains(null)) return (null, false);
        double next = ranked.Length > 1 ? ranked[1].Score : 0;
        if (ranked[0].Score >= MinScore && ranked[0].Score - next >= MinLead) return (_kinds[ranked[0].i].Kind, true);
        return (null, ranked[0].Score < Unsure);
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
