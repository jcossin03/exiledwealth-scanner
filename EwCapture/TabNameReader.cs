using EwCapture.Core.Recognition;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace EwCapture;

/// <summary>
/// Reads the open tab's name off the tab strip with Windows' built-in OCR (no
/// extra download). Copies of a tab type are told apart by their names.
/// </summary>
static class TabNameReader
{
    const int Scale = 3; // OCR reads small text much better enlarged
    internal static readonly OcrEngine? Engine =
        OcrEngine.TryCreateFromLanguage(new Language("en-US")) ?? OcrEngine.TryCreateFromUserProfileLanguages();

    public static bool Available => Engine is not null;

    /// <summary>
    /// The level a Gem tab heading names ("Level 18"), or null if it isn't legible. Its text sits at the bar's left,
    /// before x = 260 on a 1440p frame.
    /// </summary>
    public static async Task<int?> ReadLevelAsync(Frame frame1440, GemHeading heading)
    {
        if (Engine is null) return null;
        // Light small capitals on a dark bar: OCR read a third of them wrong as they are ("20", "vVEL 14", "") and all 23
        // right as dark on light, contrast stretched, 4x, with a margin (owner's presses, 2026-12-20).
        const int scale = 4, pad = 24, x0 = 42, w = 260 - x0;
        int h = heading.Bottom - heading.Top + 1, W = w * scale + 2 * pad, H = h * scale + 2 * pad;
        var px = new byte[W * H * 4];
        Array.Fill(px, (byte)255);
        for (int y = 0; y < h * scale; y++)
            for (int x = 0; x < w * scale; x++)
            {
                int s = ((heading.Top + y / scale) * frame1440.Width + x0 + x / scale) * 4, d = ((y + pad) * W + x + pad) * 4;
                double l = frame1440.Bgra[s + 2] * 0.299 + frame1440.Bgra[s + 1] * 0.587 + frame1440.Bgra[s] * 0.114;
                px[d] = px[d + 1] = px[d + 2] = (byte)Math.Clamp(255 - (l - 20) * 255 / 120, 0, 255);
            }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(px), BitmapPixelFormat.Bgra8, W, H, BitmapAlphaMode.Premultiplied);
        return GemReader.LevelOf((await Engine.RecognizeAsync(bitmap)).Text);
    }

    /// <summary>The open tab's name, or null if there's no strip or nothing legible.</summary>
    public static async Task<string?> ReadAsync(Frame frame1440)
    {
        if (Engine is null) return null;
        var tab = TabStrip.FindOpenTab(frame1440);
        if (tab is null) return null;
        int x0 = tab.Value.X0, w = tab.Value.X1 - x0 + 1, h = TabStrip.LabelBottom - TabStrip.LabelTop;
        int W = w * Scale, H = h * Scale;
        var px = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int s = ((TabStrip.LabelTop + y / Scale) * frame1440.Width + x0 + x / Scale) * 4, d = (y * W + x) * 4;
                px[d] = frame1440.Bgra[s]; px[d + 1] = frame1440.Bgra[s + 1]; px[d + 2] = frame1440.Bgra[s + 2]; px[d + 3] = 255;
            }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(px), BitmapPixelFormat.Bgra8, W, H, BitmapAlphaMode.Premultiplied);
        var result = await Engine.RecognizeAsync(bitmap);
        var name = TabStrip.CleanName(result.Text ?? "");
        return name.Length == 0 ? null : name;
    }
}
