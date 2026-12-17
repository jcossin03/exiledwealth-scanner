namespace EwCapture.Core.Recognition;

/// <summary>The item a picture match settled on, how well it fitted, and how well the next best item did.</summary>
public sealed record ItemName(string? Item, double Score, double RunnerUpScore, string? Best, string? RunnerUp);

/// <summary>
/// Names what sits in an open slot, where any item can be, by comparing it with every item's picture: masked
/// normalised cross-correlation as in <see cref="TabMatcher"/>, but in colour, since some items differ in little
/// else. It answers only when one item fits well and clearly better than any other: a stack left out is a smaller
/// mistake than one counted as something it isn't. Items that share a picture are never told apart.
/// </summary>
public sealed class ItemNamer(LayoutSet layouts, IIconSource icons)
{
    // Measured on 40 captures of 1.0, at 1080 to 2160 high (1,694 stacks in slots of their own, named as if they had
    // none): none named wrong. Left out were items that share a picture (an orb's tiers) and a few near twins.
    public const double MinScore = 0.88;
    public const double MinLead = 0.02;
    /// <summary>While some pictures are still downloading: the right one may be among them, and its lookalike alone fits well.</summary>
    public const double MinLeadIncomplete = 0.10;
    const int Size = 40;
    // Where the game draws the picture in a 70.2 px slot (measured on 1.0 captures, 2026-12-17): 68 px wide, from the
    // slot's left edge and 2 px under its top. Lined up, the right item scores about 0.95; two pixels off, 0.7.
    const double Drawn = 68 / 70.2, Below = 2;

    // Zero-mean, unit-length colour values of the picture's opaque pixels, and which pixels those are.
    sealed record Picture(string Item, int[] Pixels, float[] Values);

    readonly (string Item, string Icon)[] _items = layouts.Layouts.Values.SelectMany(l => l.Slots)
        .Where(s => s.Item is not null && s.Icon is not null && s.W == s.H).Select(s => (s.Item!, s.Icon!))
        .Concat((layouts.Open ?? []).Where(o => o.Icon is not null).Select(o => (o.Item, o.Icon!)))
        .DistinctBy(i => i.Item1).ToArray();
    Picture?[]? _pictures;

    /// <summary>What the slot at (x, y) on a 1440p frame holds. Item is null when no picture clearly fits.</summary>
    public ItemName Name(Frame f, double x, double y, double w)
    {
        var pictures = Pictures();
        double side = w * Drawn;
        // The tab can sit a pixel off its place: every picture takes its best of nine positions.
        var crops = new List<float[]>();
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var crop = new float[Size * Size * 4];
                new Plane(f.Width, f.Height, 4, f.Bgra).ResampleInto(Math.Floor(x) + dx, Math.Floor(y) + Below + dy, side, side, Size, Size, crop, null);
                crops.Add(crop);
            }
        var scores = new double[pictures.Length];
        Parallel.For(0, pictures.Length, i => scores[i] = pictures[i] is { } p ? crops.Max(c => Fit(c, p)) : -1);
        var ranked = scores.Select((s, i) => (Score: s, i)).OrderByDescending(r => r.Score).Take(2).ToArray();
        if (ranked.Length == 0 || ranked[0].Score < 0) return new ItemName(null, 0, 0, null, null);
        var (best, next) = (ranked[0], ranked.Length > 1 ? ranked[1] : (Score: 0.0, i: -1));
        var name = _items[best.i].Item;
        bool sure = best.Score >= MinScore && best.Score - next.Score >= (pictures.Contains(null) ? MinLeadIncomplete : MinLead);
        return new ItemName(sure ? name : null, best.Score, next.Score, name, next.i < 0 ? null : _items[next.i].Item);
    }

    /// <summary>Loaded at the first open slot with something in it: most tabs have none. Missing pictures are tried again.</summary>
    Picture?[] Pictures()
    {
        _pictures ??= new Picture?[_items.Length];
        for (int i = 0; i < _items.Length; i++) _pictures[i] ??= Load(_items[i].Item, _items[i].Icon);
        return _pictures;
    }

    Picture? Load(string item, string path)
    {
        if (icons.Get(path) is not { } icon) return null;
        var rgba = new float[Size * Size * 4];
        new Plane(icon.Width, icon.Height, 4, icon.Rgba).ResampleInto(0, 0, icon.Width, icon.Height, Size, Size, rgba, null);
        var pixels = new List<int>();
        for (int yy = 0; yy < Size; yy++)
            for (int xx = 0; xx < Size; xx++)
            {
                // The stack count is drawn over the top left corner.
                bool corner = yy < (int)(Size * 0.35) && xx < (int)(Size * 0.5);
                if (!corner && rgba[(yy * Size + xx) * 4 + 3] > 200) pixels.Add(yy * Size + xx);
            }
        if (pixels.Count < 100) return null;
        var v = new float[pixels.Count * 3];
        for (int k = 0; k < pixels.Count; k++)
            for (int c = 0; c < 3; c++) v[k * 3 + c] = rgba[pixels[k] * 4 + c];
        Normalise(v);
        return new Picture(item, pixels.ToArray(), v);
    }

    static double Fit(float[] crop, Picture p)
    {
        // The frame is BGRA, the picture RGBA. One pass: the picture's values are already centred and scaled.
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

    static void Normalise(float[] v)
    {
        double mean = v.Average(x => (double)x), len = Math.Sqrt(v.Sum(x => (x - mean) * (x - mean))) + 1e-9;
        for (int i = 0; i < v.Length; i++) v[i] = (float)((v[i] - mean) / len);
    }
}
