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
    /// pictures in its cells, 12 to a row. Headings are flat dark bars, cells dark with darker dividers. A gem is
    /// "kind", "kind:IV" (its roman numeral drawn at the bottom right) or "kind/covered" (an overlay over its left half).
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
                    if (k < gems.Length) Gem(f, gems[k], Left + c * Pitch, y);
                }
            }
            y += 7;
        }
        // Clip to the list: what's past its bottom edge is the panel's frame.
        Fill(0, GemReader.ListBottom + 1, W, H, 40);
        Fill(0, 0, W, GemReader.ListTop, 40);
        return new Frame(W, H, f);
    }

    static void Gem(byte[] f, string spec, int x0, int y0)
    {
        var kind = spec.Split(':', '/')[0];
        Draw(f, Pictures[kind], x0, y0);
        void Px(int x, int y, byte v) { int yy = y0 + y; if (yy < 0 || yy > GemReader.ListBottom) return; int d = (yy * W + x0 + x) * 4; f[d] = f[d + 1] = f[d + 2] = v; }
        if (spec.EndsWith("/covered"))
            for (int y = 0; y < Cell; y++) for (int x = 0; x < Cell / 2; x++) Px(x, y, (byte)(60 + (x * 7 + y * 3) % 50));
        if (spec.Split(':') is [_, var numeral])
        {
            // The game's numeral: near-white strokes 13 px high, right-aligned, an I 2 px wide, a V 11 px, 2 px apart.
            for (int y = 38; y < Cell; y++) for (int x = 24; x < Cell; x++) Px(x, y, 30);
            int right = 58;
            foreach (var ch in numeral.Reverse())
            {
                int w = ch == 'I' ? 2 : 11, left = right - w;
                for (int y = 0; y < 13; y++)
                    for (int x = 0; x < w; x++)
                    {
                        bool on = ch == 'I' || Math.Abs(x - (w - 1) / 2.0 * y / 12.0) < 1.2 || Math.Abs((w - 1 - x) - (w - 1) / 2.0 * y / 12.0) < 1.2;
                        if (on) Px(left + x, 44 + y, 240);
                    }
                right = left - 2;
            }
        }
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
    public void TheLastHeadingCountsWhenTheListEndsAboveTheEdgeAndSupportGemsGoByTheirNumeral()
    {
        // Uncut support gems are all filed under "Level 1"; each one's level is its numeral.
        var f = Tab(260, (3, ["skill", "skill"]), (1, ["cut", "skill", "support:I", "support:II", "support:III", "support:IV", "support:V", "support:V"]));
        var r = Read(f, 3, 1);
        Assert.NotNull(r);
        Assert.Equal((1, 3), (r.Low, r.High));
        Assert.Equal("1 Uncut Skill Gem (Level 1), 2 Uncut Skill Gem (Level 3), 1 Uncut Support Gem (Level 1), 1 Uncut Support Gem (Level 2), "
            + "1 Uncut Support Gem (Level 3), 1 Uncut Support Gem (Level 4), 2 Uncut Support Gem (Level 5)", Counts(r));
        Assert.Equal(1, r.Unnamed); // the cut gem
    }

    [Fact]
    public void AHeadingWhoseLastRowOnScreenIsntFullHasEnded()
    {
        // Eleven rows fill the list to its edge. Ten full rows and three more gems: the eleventh row isn't full, so
        // level 20 ends there. Eleven full rows and a few more past the edge: it doesn't.
        var ends = Read(Tab(260, (20, Many("skill", 123))), 20);
        Assert.NotNull(ends);
        Assert.Equal("123 Uncut Skill Gem (Level 20)", Counts(ends));
        var go = new GemReader(Set(), new Icons(Pictures));
        var more = Tab(260, (20, Many("skill", 140)));
        Assert.Null(go.Read(more, go.Headings(more)!, [20]));
    }

    [Fact]
    public void AGemSomethingCoversSkipsItsHeadingOnly()
    {
        // An overlay over a level 18 gem: 18 can't be counted (it would lower the stored count); 20 and 17 still are,
        // and 19 (no heading between 20 and 18) holds none.
        var f = Tab(260, (20, ["skill"]), (18, ["skill", "skill/covered", "skill"]), (17, ["skill"]));
        var r = Read(f, 20, 18, 17);
        Assert.NotNull(r);
        Assert.Equal([17, 19, 20], r.Levels);
        Assert.Equal("1 Uncut Skill Gem (Level 17), 1 Uncut Skill Gem (Level 20)", Counts(r));
    }

    [Fact]
    public void ASupportGemWhoseNumeralIsUnreadableSkipsLevelOne()
    {
        var f = Tab(260, (3, ["skill"]), (1, ["support:I", "support"]));
        var r = Read(f, 3, 1);
        Assert.NotNull(r);
        Assert.Equal([2, 3], r.Levels);
        Assert.Equal("1 Uncut Skill Gem (Level 3)", Counts(r));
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
    public void AHeadingWithAnUnreadableOrOutOfOrderLevelIsSkipped()
    {
        var f = Tab(260, (20, ["skill"]), (19, ["skill"]), (18, ["skill"]), (17, ["skill"]));
        // Neither 18 nor the levels next to an unread heading are vouched for.
        Assert.Equal([17, 19, 20], Read(f, 20, 19, null, 17)?.Levels);
        Assert.Equal([17, 18, 20], Read(f, 20, 21, 18, 17)?.Levels);
        Assert.Equal([17, 18, 19], Read(f, null, 19, 18, 17)?.Levels);
        Assert.Null(Read(f, null, null, null, null));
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

    /// <summary>The owner's presses of 2026-12-20 on the Uncut view, levels as OCR read them, where scanner/fixtures holds them.</summary>
    [Theory]
    // The bottom: headings 9, 6, 3 and 1; level 1 ends in a part-filled row; supports I to V by numeral; two lineage
    // supports; 7 cut gems.
    [InlineData("b234dd29", new[] { 9, 6, 3, 1 }, "1-9", "1 Cirel's Cultivation, 1 Kalisa's Crescendo, 1 Uncut Skill Gem (Level 1), "
        + "2 Uncut Skill Gem (Level 3), 2 Uncut Skill Gem (Level 9), 4 Uncut Support Gem (Level 1), "
        + "3 Uncut Support Gem (Level 2), 2 Uncut Support Gem (Level 3), 5 Uncut Support Gem (Level 4), 30 Uncut Support Gem (Level 5)", 7)]
    // The middle, a voice chat overlay over level 11's first gems: 11 skipped, the rest read.
    [InlineData("3e74e995", new[] { 13, 12, 11, 10, 9, 6, 3 }, "3-10, 12-13", "2 Uncut Skill Gem (Level 10), 2 Uncut Skill Gem (Level 12), "
        + "3 Uncut Skill Gem (Level 13), 2 Uncut Skill Gem (Level 3), 2 Uncut Skill Gem (Level 9), 4 Uncut Spirit Gem (Level 12), 1 Uncut Spirit Gem (Level 13)", 1)]
    public void ReadsTheOwnersPresses(string id, int[] levels, string spans, string counts, int unnamed)
    {
        var dir = Environment.GetEnvironmentVariable("EW_FIXTURES") ?? Path.Combine(ScannerDir(), "fixtures");
        var file = Directory.Exists(dir) ? Directory.GetFiles(dir, id + "*.png").SingleOrDefault() : null;
        if (file is null) return; // a capture is game art: not in git, so not in CI
        var reader = new GemReader(new LayoutSet("v", "p", [], Gems: OwnersGems()), RecognitionTests.CdnIconsFor(Path.Combine(dir, "icons")));
        var frame = RecognitionTests.LoadFrame(file).NormalisedTo1440();
        var headings = reader.Headings(frame);
        Assert.NotNull(headings);
        Assert.Equal(levels.Length, headings.Count);
        var r = reader.Read(frame, headings, levels.Select(l => (int?)l).ToList());
        Assert.NotNull(r);
        Assert.Equal(spans, GemRead.Spans(r.Levels));
        Assert.Equal(counts, Counts(r));
        Assert.Equal(unnamed, r.Unnamed);
    }

    static GemItem[] OwnersGems() => JsonDocument.Parse(File.ReadAllText(Path.Combine(ScannerDir(), "..", "worker", "data", "gems.json"))).RootElement.GetProperty("gems")
        .EnumerateArray().Select(g => new GemItem(g.GetProperty("item").GetString()!, g.GetProperty("icon").GetString())).ToArray();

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
