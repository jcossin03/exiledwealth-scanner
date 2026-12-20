using System.Text.Json;
using EwCapture.Core.Recognition;

namespace EwCapture.Tests;

/// <summary>
/// Reading the Gem tab, which scrolls: uncut gems counted under the level headings seen whole. On a tab drawn here
/// (real captures are game art and stay out of git), and on the owner's capture where scanner/fixtures has it.
/// </summary>
public class GemReaderTests
{
    const int Side = 64, W = 1100, H = 1440;
    const int Left = 42, Pitch = 64, Cell = 60;

    /// <summary>A round picture with its own pattern (see ItemNamerTests), standing in for one kind's picture.</summary>
    static IconImage Picture(int seed)
    {
        var rnd = new Random(seed);
        var blobs = Enumerable.Range(0, 14).Select(_ => (X: rnd.Next(Side), Y: rnd.Next(Side), R: rnd.Next(5, 14), C: (rnd.Next(80, 255), rnd.Next(80, 255), rnd.Next(80, 255)))).ToArray();
        var px = new byte[Side * Side * 4];
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                (int R, int G, int B) c = (120, 120, 140);
                foreach (var b in blobs) if ((x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y) < b.R * b.R) c = b.C;
                int i = (y * Side + x) * 4;
                (px[i], px[i + 1], px[i + 2]) = ((byte)c.R, (byte)c.G, (byte)c.B);
                px[i + 3] = (byte)((x - 32) * (x - 32) + (y - 32) * (y - 32) < 30 * 30 ? 255 : 0);
            }
        return new IconImage(Side, Side, px);
    }

    sealed class Icons(Dictionary<string, IconImage> all) : IIconSource { public IconImage? Get(string path) => all.GetValueOrDefault(path); }

    static readonly Dictionary<string, IconImage> Pictures = new() { ["skill"] = Picture(1), ["spirit"] = Picture(2), ["support"] = Picture(3), ["cut"] = Picture(4) };

    static LayoutSet Set() => new("v", "p", [], Gems: [
        .. Enumerable.Range(1, 20).Select(l => new GemItem($"Uncut Skill Gem (Level {l})", "skill")),
        .. Enumerable.Range(4, 17).Select(l => new GemItem($"Uncut Spirit Gem (Level {l})", "spirit")),
        .. Enumerable.Range(1, 5).Select(l => new GemItem($"Uncut Support Gem (Level {l})", "support")),
    ]);

    /// <summary>
    /// A Gem tab as the game draws it, scrolled so the list starts at `start`: per heading, its level and the
    /// pictures in its cells, 12 to a row. Headings are flat dark bars, cells dark with darker dividers.
    /// </summary>
    static Frame Tab(int start, params (int Level, string[] Gems)[] sections)
    {
        var f = new byte[W * H * 4];
        void Fill(int x0, int y0, int x1, int y1, byte v)
        {
            for (int y = Math.Max(y0, 0); y < Math.Min(y1, H); y++)
                for (int x = x0; x < x1; x++) { int i = (y * W + x) * 4; (f[i], f[i + 1], f[i + 2], f[i + 3]) = (v, v, v, 255); }
        }
        Fill(0, 0, W, H, 40);
        int y = start;
        foreach (var (_, gems) in sections)
        {
            Fill(36, y, 812, y + 26, 13); // the heading's bar ("Level N" text left of x = 300 isn't drawn: the test reads levels itself)
            y += 26 + 7;
            int rows = Math.Max(1, (gems.Length + 11) / 12);
            for (int r = 0; r < rows; r++, y += Pitch)
            {
                Fill(Left - 4, y - 2, Left + 12 * Pitch, y + Pitch - 2, 4); // dividers
                for (int c = 0; c < 12; c++)
                {
                    Fill(Left + c * Pitch + 1, y, Left + c * Pitch + Cell + 1, y + Cell, 20); // an empty cell
                    int k = r * 12 + c;
                    if (k < gems.Length) Draw(f, Pictures[gems[k]], Left + c * Pitch, y);
                }
            }
            y += 7;
        }
        // Clip to the list: what's past its bottom edge is the panel's frame.
        Fill(0, GemReader.ListBottom + 1, W, H, 40);
        Fill(0, 0, W, GemReader.ListTop, 40);
        return new Frame(W, H, f);
    }

    static void Draw(byte[] f, IconImage icon, int x0, int y0)
    {
        for (int y = 0; y < Cell; y++)
            for (int x = 0; x < Cell; x++)
            {
                int s = (y * Side / Cell * Side + x * Side / Cell) * 4, yy = y0 + y;
                if (icon.Rgba[s + 3] == 0 || yy < 0 || yy > GemReader.ListBottom) continue;
                int d = (yy * W + x0 + x) * 4;
                (f[d], f[d + 1], f[d + 2]) = (icon.Rgba[s + 2], icon.Rgba[s + 1], icon.Rgba[s]);
            }
    }

    static string[] Many(string kind, int n) => Enumerable.Repeat(kind, n).ToArray();

    static GemRead? Read(Frame f, params int?[] levels)
    {
        var reader = new GemReader(Set(), new Icons(Pictures));
        var headings = reader.Headings(f);
        Assert.NotNull(headings);
        return reader.Read(f, headings, levels.Take(headings.Count).Concat(Enumerable.Repeat((int?)null, Math.Max(0, headings.Count - levels.Length))).ToList());
    }

    static string Counts(GemRead r) => string.Join(", ", r.Counts.Select(c => $"{c.Count} {c.Item}"));

    [Fact]
    public void CountsUnderTheHeadingsSeenWholeAndNotTheOneTheEdgeCuts()
    {
        // 20: one skill gem. 19: none. 18: 30 skill gems and a spirit gem. 17: cut off by the bottom edge.
        var f = Tab(260, (20, ["skill"]), (19, []), (18, [.. Many("skill", 30), "spirit"]), (17, Many("skill", 60)));
        var r = Read(f, 20, 19, 18, 17);
        Assert.NotNull(r);
        Assert.Equal((18, 20), (r.Low, r.High));
        Assert.Equal("30 Uncut Skill Gem (Level 18), 1 Uncut Skill Gem (Level 20), 1 Uncut Spirit Gem (Level 18)", Counts(r));
    }

    [Fact]
    public void TheLastHeadingCountsWhenTheListEndsAboveTheEdge()
    {
        var f = Tab(260, (5, Many("support", 3)), (4, ["support", "skill", "cut"]));
        var r = Read(f, 5, 4);
        Assert.NotNull(r);
        Assert.Equal((4, 5), (r.Low, r.High));
        Assert.Equal("1 Uncut Skill Gem (Level 4), 1 Uncut Support Gem (Level 4), 3 Uncut Support Gem (Level 5)", Counts(r));
        Assert.Equal(1, r.Unnamed); // the cut gem
    }

    [Fact]
    public void GemsAboveTheFirstHeadingAreLeftToTheReadThatSeesTheirHeading()
    {
        // Scrolled: level 12's last row shows above level 11's heading.
        var f = Tab(150, (12, Many("skill", 24)), (11, Many("skill", 2)), (10, ["spirit"]));
        var r = Read(f, 11, 10); // the headings on screen
        Assert.NotNull(r);
        Assert.Equal((10, 11), (r.Low, r.High));
        Assert.Equal("2 Uncut Skill Gem (Level 11), 1 Uncut Spirit Gem (Level 10)", Counts(r));
    }

    [Fact]
    public void AHeadingWithAnUnreadableOrOutOfOrderLevelEndsWhatThePressVouchesFor()
    {
        var f = Tab(260, (20, ["skill"]), (19, ["skill"]), (18, ["skill"]), (17, ["skill"]));
        Assert.Equal((19, 20), Read(f, 20, 19, null, 17) is { } a ? (a.Low, a.High) : default);
        Assert.Equal((20, 20), Read(f, 20, 21, 18, 17) is { } b ? (b.Low, b.High) : default);
        Assert.Null(Read(f, null, 19, 18, 17));
    }

    [Fact]
    public void WithTheSkillFilterOnThereIsNothingToCount()
    {
        // Cut gems only: the levels are seen, no uncut gem is. The site then changes nothing (it updates the kinds counted).
        var f = Tab(260, (20, ["cut"]), (19, Many("cut", 5)), (18, ["cut"]));
        var r = Read(f, 20, 19, 18);
        Assert.NotNull(r);
        Assert.Empty(r.Counts);
        Assert.Equal(7, r.Unnamed);
    }

    [Theory]
    [InlineData("Level 18", 18)]
    [InlineData("LEVEL 20", 20)]
    [InlineData(" Level  3 ", 3)]
    [InlineData("Level18", 18)]
    [InlineData("Level", null)]
    [InlineData("Level 18 Uncut", null)]
    [InlineData("Quality 20", null)]
    [InlineData("Level 0", null)]
    [InlineData(null, null)]
    public void AHeadingsTextBecomesItsLevel(string? text, int? level) => Assert.Equal(level, GemReader.LevelOf(text));

    [Fact]
    public void AnotherTabIsNotTheGemTab()
    {
        var plain = new byte[W * H * 4];
        for (int i = 0; i < plain.Length; i += 4) (plain[i], plain[i + 1], plain[i + 2], plain[i + 3]) = (30, 30, 30, 255);
        Assert.Null(new GemReader(Set(), new Icons(Pictures)).Headings(new Frame(W, H, plain)));
    }

    /// <summary>The owner's Gem tab, default view (cut and uncut gems), where scanner/fixtures holds it.</summary>
    [Fact]
    public void ReadsTheOwnersGemTab()
    {
        var dir = Environment.GetEnvironmentVariable("EW_FIXTURES") ?? Path.Combine(ScannerDir(), "fixtures");
        var file = Directory.Exists(dir) ? Directory.GetFiles(dir, "01a4685c*.png").SingleOrDefault() : null;
        if (file is null) return; // a capture is game art: not in git, so not in CI
        var gems = JsonDocument.Parse(File.ReadAllText(Path.Combine(ScannerDir(), "..", "worker", "data", "gems.json"))).RootElement.GetProperty("gems")
            .EnumerateArray().Select(g => new GemItem(g.GetProperty("item").GetString()!, g.GetProperty("icon").GetString())).ToArray();
        var reader = new GemReader(new LayoutSet("v", "p", [], Gems: gems), RecognitionTests.CdnIconsFor(Path.Combine(dir, "icons")));
        var frame = RecognitionTests.LoadFrame(file).NormalisedTo1440();
        var headings = reader.Headings(frame);
        Assert.NotNull(headings);
        Assert.Equal(4, headings.Count); // 20, 19, 18 and 17, cut off
        var r = reader.Read(frame, headings, [20, 19, 18, 17]);
        Assert.NotNull(r);
        Assert.Equal((18, 20), (r.Low, r.High));
        // Level 18's last three rows are spirit gems (0.93 to 0.97 on that picture, 0.32 on the skill gem's).
        Assert.Equal("16 Uncut Skill Gem (Level 18), 8 Uncut Skill Gem (Level 19), 25 Uncut Spirit Gem (Level 18), 2 Uncut Spirit Gem (Level 19)", Counts(r));
        Assert.Equal(9, r.Unnamed); // cut gems: one at 20, eight at 18
    }

    static string ScannerDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "EwCapture.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("scanner/ not found above the test binaries");
    }
}
