using EwCapture.Core.Recognition;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace EwCapture;

/// <summary>
/// Reads the waystone or tablet tooltip on a press's screen copy with Windows' built-in OCR. The whole window is
/// recognised once at its own size to find the tooltip, then the tooltip again enlarged, twice or three times, for
/// ItemTooltip (Core) to compare. About half a second in all.
/// </summary>
static class TooltipReader
{
    /// <summary>
    /// The tooltip on a 1440p-high copy of the whole window, or null when there's none.
    /// </summary>
    public static async Task<TooltipRead?> ReadAsync(OcrEngine engine, Frame frame1440, ItemTooltip tooltips)
    {
        Task<IReadOnlyList<TextLine>> Window(bool luma) => Recognise(engine, frame1440, 0, 0, frame1440.Width, frame1440.Height, 1, luma);
        var window = await Window(luma: false);
        var spot = tooltips.Find(window);
        if (spot is null && tooltips.Hinted(window)) spot = tooltips.Find([.. window, .. await Window(luma: true)]);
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
    /// </summary>
    internal static async Task<IReadOnlyList<TextLine>> Recognise(OcrEngine engine, Frame f, int left, int top, int w, int h, int scale, bool luma)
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
                    tone[y * w + x] = Math.Clamp(255 - (luma ? (v - 30) * 255 / 130 : (v - 60) * 255 / 160), 0, 255);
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
