using System.Text.Json;
using System.Text.RegularExpressions;

namespace EwCapture.Core.Recognition;

/// <summary>
/// Reads a slot's stack count: white digits with a dark outline in its top-left
/// corner. Greedy left-to-right template match; the first glyph may start anywhere
/// in the corner, later ones follow closely. Big stacks are shortened ("39.2K").
/// Templates (0-9, ".", "K") were cut from our own captures.
/// </summary>
public sealed partial class CountReader
{
    const int BandTop = 2, BandRows = 22, BandCols = 62;
    // The row offsets tried around the slot, and the strip of rows that covers them all.
    const int MaxDy = 8, StripRows = BandRows + 2 * MaxDy;
    const double MinGlyph = 0.75;

    readonly (string Glyph, int W, float[] Ink)[] _templates;
    // Each template minus its mean, and its sum of squares: the template's half of Ncc, worked out once with
    // the arithmetic Ncc used to repeat for every window, so every score comes out bit for bit the same.
    readonly (double[] Centred, double SumSq)[] _centred;

    public CountReader(string templatesJson)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, TemplateJson>>(templatesJson)
                  ?? throw new JsonException("no templates");
        _templates = raw.Select(kv => (kv.Key, kv.Value.w, kv.Value.ink)).ToArray();
        if (_templates.Any(t => t.Ink.Length != t.W * BandRows)) throw new JsonException("template size mismatch");
        _centred = _templates.Select(t => Centre(t.Ink)).ToArray();
    }

    public static CountReader FromEmbedded()
    {
        using var s = typeof(CountReader).Assembly.GetManifestResourceStream("EwCapture.Core.digits.json")
                      ?? throw new InvalidOperationException("digits.json not embedded");
        return new CountReader(new StreamReader(s).ReadToEnd());
    }

    sealed record TemplateJson(int w, int h, float[] ink);

    /// <summary>The count in the slot whose top-left is (x, y) on a 1440p frame, or null.</summary>
    public (int Count, double Confidence)? Read(Frame f, int x, int y)
    {
        (string Text, double Conf) best = ("", 0);
        // The detected slot can sit a few pixels off the digits: take the row offset that reads best.
        // One strip of ink covers all the offsets; each reads its 22 rows of it.
        var strip = Strip(f, x, y - MaxDy);
        var inkCols = new int[BandCols + 1];
        for (int dy = -MaxDy; dy <= MaxDy; dy++)
        {
            var r = ReadAt(strip, (dy + MaxDy) * BandCols, inkCols);
            if (r.Text.Length > best.Text.Length || (r.Text.Length == best.Text.Length && r.Conf > best.Conf)) best = r;
        }
        var v = Value(best.Text);
        return v is null ? null : (v.Value, best.Conf);
    }

    /// <summary>The digits in the band whose first row starts at index <paramref name="top"/> of the strip.</summary>
    (string Text, double Conf) ReadAt(float[] strip, int top, int[] inkCols)
    {
        // inkCols[c]: how many of the band's columns [0, c) hold any ink at all.
        for (int c = 0; c < BandCols; c++)
        {
            bool any = false;
            for (int r = 0; r < BandRows && !any; r++) any = strip[top + r * BandCols + c] != 0;
            inkCols[c + 1] = inkCols[c] + (any ? 1 : 0);
        }
        int pos = 2;
        var text = "";
        double conf = 1;
        while (pos < BandCols - 4)
        {
            (double Score, string Glyph, int End)? best = null;
            int maxShift = text.Length == 0 ? 10 : 3;
            for (int shift = 0; shift <= maxShift; shift++)
                for (int t = 0; t < _templates.Length; t++)
                {
                    var (glyph, w, _) = _templates[t];
                    int p = pos + shift;
                    if (p + w > BandCols) continue;
                    // A window with no ink is uniform, which Ncc scores exactly 0, below MinGlyph. Such a score
                    // could only be the best of a round that stops here anyway, so skipping it changes nothing:
                    // not the glyph read, not where the next one starts, not the confidence.
                    if (inkCols[p + w] == inkCols[p]) continue;
                    double sc = Ncc(strip, top, p, w, _centred[t]);
                    if (best is null || sc > best.Value.Score) best = (sc, glyph, p + w);
                }
            if (best is null || best.Value.Score < MinGlyph) break;
            text += best.Value.Glyph;
            pos = best.Value.End - 1;
            conf = Math.Min(conf, best.Value.Score);
            if (text.Length >= 5) break;
        }
        return (text, conf);
    }

    /// <summary>"Ink" per pixel of the count corner, bright and unsaturated, 0..1: <see cref="StripRows"/> rows from y + BandTop.</summary>
    static float[] Strip(Frame f, int x, int y)
    {
        var strip = new float[StripRows * BandCols];
        for (int r = 0; r < StripRows; r++)
        {
            int yy = y + BandTop + r;
            if (yy < 0 || yy >= f.Height) continue;
            for (int c = 0; c < BandCols; c++)
            {
                int xx = x + c;
                if (xx < 0 || xx >= f.Width) continue;
                int p = (yy * f.Width + xx) * 4;
                int b = f.Bgra[p], g = f.Bgra[p + 1], rr = f.Bgra[p + 2];
                int mn = Math.Min(rr, Math.Min(g, b)), mx = Math.Max(rr, Math.Max(g, b));
                strip[r * BandCols + c] = mx - mn < 50 ? Math.Clamp((mn - 120) / 120f, 0, 1) : 0;
            }
        }
        return strip;
    }

    /// <summary>A template minus its mean, and the sum of the squares: summed in the order Ncc used to.</summary>
    static (double[] Centred, double SumSq) Centre(float[] t)
    {
        double mb = 0;
        for (int i = 0; i < t.Length; i++) mb += t[i];
        mb /= t.Length;
        var centred = new double[t.Length];
        double bb = 0;
        for (int i = 0; i < t.Length; i++) { double b = t[i] - mb; centred[i] = b; bb += b * b; }
        return (centred, bb);
    }

    /// <summary>
    /// Zero-mean normalised correlation of the band's columns [p, p+w) with a template (centred, see
    /// <see cref="Centre"/>). The band is the strip's <see cref="BandRows"/> rows from index <paramref name="top"/>.
    /// </summary>
    static double Ncc(float[] strip, int top, int p, int w, (double[] Centred, double SumSq) t)
    {
        int n = BandRows * w;
        double ma = 0;
        for (int r = 0; r < BandRows; r++)
            for (int c = 0; c < w; c++) ma += strip[top + r * BandCols + p + c];
        ma /= n;
        double ab = 0, aa = 0;
        for (int r = 0; r < BandRows; r++)
            for (int c = 0; c < w; c++)
            {
                double a = strip[top + r * BandCols + p + c] - ma, b = t.Centred[r * w + c];
                ab += a * b; aa += a * a;
            }
        double den = Math.Sqrt(aa * t.SumSq);
        return ab / (den == 0 ? 1 : den);
    }

    [GeneratedRegex(@"^(\d+(?:\.\d)?)(K?)$")]
    private static partial Regex CountText();

    /// <summary>"39.2K" -> 39200, "743" -> 743; null for anything malformed.</summary>
    public static int? Value(string text)
    {
        var m = CountText().Match(text);
        if (!m.Success) return null;
        double v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return (int)Math.Round(m.Groups[2].Value == "K" ? v * 1000 : v);
    }
}
