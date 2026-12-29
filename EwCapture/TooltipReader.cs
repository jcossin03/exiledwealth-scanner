using EwCapture.Core.Recognition;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace EwCapture;

/// <summary>
/// Reads the waystone or tablet tooltip, or the map's mod list, on a press's screen copy with Windows' built-in OCR.
/// The whole window is recognised once at its own size to find either, then that part again enlarged, for
/// ItemTooltip or MapList (Core) to compare. About half a second in all.
/// </summary>
static class TooltipReader
{
    /// <summary>All the text on a 1440p-high copy of the whole window: where the two below look first.</summary>
    public static Task<IReadOnlyList<TextLine>> WindowAsync(OcrEngine engine, Frame frame1440, bool luma = false) =>
        Recognise(engine, frame1440, 0, 0, frame1440.Width, frame1440.Height, 1, luma);

    /// <summary>The map's mod list, or null when there's none up.</summary>
    public static async Task<MapListRead?> ReadMapAsync(OcrEngine engine, Frame frame1440, IReadOnlyList<TextLine> window, MapList maps)
    {
        if (maps.Find(window, frame1440.Width) is not { } spot) return null;
        Task<IReadOnlyList<TextLine>> Pass(int scale, bool luma) => Recognise(engine, frame1440, spot.X, spot.Y, spot.W, spot.H, scale, luma, spot.Left);
        var passes = new List<IReadOnlyList<TextLine>> { window, await Pass(2, false), await Pass(3, false) };
        if (spot.Left)
        {
            passes.Add(await Pass(4, false));
            // The map's name is across the window from this list, and grey: brightness reads it best.
            int x = Math.Max(0, frame1440.Width - 800);
            foreach (var (scale, luma) in new[] { (1, true), (2, true), (3, true) }) passes.Add(await Recognise(engine, frame1440, x, 0, frame1440.Width - x, 120, scale, luma));
        }
        var read = maps.Read(spot, passes, frame1440);
        if (read.Unsure.Count == 0) return read;
        // By brightness as well: that settles most of what's unsure on a smaller screen.
        passes.AddRange([await Pass(2, true), await Pass(3, true)]);
        return maps.Read(spot, passes, frame1440);
    }

    /// <summary>The tooltip, or null when there's none.</summary>
    public static async Task<TooltipRead?> ReadAsync(OcrEngine engine, Frame frame1440, IReadOnlyList<TextLine> window, ItemTooltip tooltips)
    {
        var spot = tooltips.Find(window);
        if (spot is null && tooltips.Hinted(window)) spot = tooltips.Find([.. window, .. await WindowAsync(engine, frame1440, luma: true)]);
        if (spot is null) return null;
        Task<IReadOnlyList<TextLine>> Pass(int scale, bool luma) => Recognise(engine, frame1440, spot.X, spot.Y, spot.W, spot.H, scale, luma);
        var passes = new List<IReadOnlyList<TextLine>> { await Pass(2, false), await Pass(3, false) };
        var read = tooltips.Read(frame1440, spot, passes);
        if (read.Text is not null && !read.Unchecked) return read;
        // Brightness instead of the strongest colour: worse over a busy background, better at the numbers under the name.
        passes.Add(await Pass(3, true));
        return tooltips.Read(frame1440, spot, passes);
    }

    /// <summary>
    /// The text in part of a frame, as dark on light with the contrast stretched, enlarged, with a margin. By default
    /// a pixel's brightness is its strongest colour, which keeps the blue modifier lines as bright as the white ones.
    /// <paramref name="dim"/> is for the pause menu's list, whose text is 100 at its brightest: stretched like the rest
    /// it stays faint, and "+1" comes back as "41".
    /// </summary>
    internal static async Task<IReadOnlyList<TextLine>> Recognise(OcrEngine engine, Frame f, int left, int top, int w, int h, int scale, bool luma, bool dim = false)
    {
        const int pad = 24;
        w = Math.Min(w, f.Width - left);
        h = Math.Min(h, f.Height - top);
        int W = w * scale + 2 * pad, H = h * scale + 2 * pad;
        if (W > OcrEngine.MaxImageDimension || H > OcrEngine.MaxImageDimension) return [];
        var px = await Task.Run(() =>
        {
            var src = f.Bgra;
            var tone = new float[w * h];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int i = ((top + y) * f.Width + left + x) * 4;
                    float v = luma ? src[i + 2] * 0.299f + src[i + 1] * 0.587f + src[i] * 0.114f : Math.Max(src[i], Math.Max(src[i + 1], src[i + 2]));
                    var (black, range) = (dim, luma) switch { (true, false) => (40, 70), (true, true) => (20, 50), (_, true) => (30, 130), _ => (60, 160) };
                    tone[y * w + x] = Math.Clamp(255 - (v - black) * 255 / range, 0, 255);
                }
            });
            var o = new byte[W * H * 4];
            Array.Fill(o, (byte)255);
            Parallel.For(0, h * scale, y =>
            {
                float fy = Math.Clamp((y + 0.5f) / scale - 0.5f, 0, h - 1);
                int y0 = (int)fy, y1 = Math.Min(h - 1, y0 + 1);
                for (int x = 0; x < w * scale; x++)
                {
                    float fx = Math.Clamp((x + 0.5f) / scale - 0.5f, 0, w - 1);
                    int x0 = (int)fx, x1 = Math.Min(w - 1, x0 + 1);
                    float a = fx - x0, b = fy - y0;
                    float v = (tone[y0 * w + x0] * (1 - a) + tone[y0 * w + x1] * a) * (1 - b) + (tone[y1 * w + x0] * (1 - a) + tone[y1 * w + x1] * a) * b;
                    int d = ((y + pad) * W + x + pad) * 4;
                    o[d] = o[d + 1] = o[d + 2] = (byte)v;
                }
            });
            return o;
        });
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(px), BitmapPixelFormat.Bgra8, W, H, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        var lines = new List<TextLine>();
        foreach (var l in result.Lines)
        {
            double x0 = l.Words.Min(b => b.BoundingRect.Left), x1 = l.Words.Max(b => b.BoundingRect.Right);
            double y0 = l.Words.Min(b => b.BoundingRect.Top), y1 = l.Words.Max(b => b.BoundingRect.Bottom);
            lines.Add(new(l.Text, left + (x0 - pad) / scale, top + (y0 - pad) / scale, (x1 - x0) / scale, (y1 - y0) / scale));
        }
        return lines;
    }
}
