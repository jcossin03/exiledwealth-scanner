using System.Text.Json;
using EwCapture.Core.Recognition;

namespace EwCapture.Tests;

/// <summary>
/// Map mod lists (Tab) as Windows' OCR read them off real screenshots of four maps, two of them on a controller's pause menu (map-lists.json: each line's text and
/// box; the server's city is replaced), checked against the lists copied out by eye. The screenshots hold game art, so they aren't in the repository.
/// </summary>
public class MapListTests
{
    sealed record Sample(string Capture, JsonElement[][][] Passes, string Area, string[] Mods);

    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static T Load<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), Web)!;
    static readonly MapList Maps = new(Load<MapMods>("map-mods.json").Area!);
    static readonly Dictionary<string, Sample> Samples = Load<Sample[]>("map-lists.json").ToDictionary(s => s.Capture);
    public static TheoryData<string> Captures => [.. Samples.Keys];

    const int Width = 3440;
    const string Slick = "3dfd8c45", VaalCity = "468b2bb1", Finished = "615020ec", Paused = "296662b6", Dim = "7f566048";

    /// <summary>A sample's recognitions, with every line passed through <paramref name="change"/> (null drops it).</summary>
    static List<IReadOnlyList<TextLine>> Passes(string capture, Func<int, string, string?>? change = null) =>
        [.. Samples[capture].Passes.Select((p, i) => (IReadOnlyList<TextLine>)[.. p
            .Select(l => new TextLine(l[0].GetString()!, l[1].GetDouble(), l[2].GetDouble(), l[3].GetDouble(), l[4].GetDouble()))
            .Select(l => (Line: l, Text: change is null ? l.Text : change(i, l.Text))).Where(l => l.Text is not null).Select(l => l.Line with { Text = l.Text! })])];

    static MapListRead Read(string capture, Func<int, string, string?>? change = null, Frame? frame = null)
    {
        var spot = Maps.Find(Passes(capture)[0], Width);
        Assert.NotNull(spot);
        return Maps.Read(spot, Passes(capture, change), frame);
    }

    [Theory, MemberData(nameof(Captures))]
    public void ReadsEveryLineInTheGamesOwnWords(string capture)
    {
        var read = Read(capture);
        Assert.Empty(read.Unsure);
        Assert.Equal(Samples[capture].Mods, read.Mods);
        Assert.Equal(Samples[capture].Area, read.Area);
    }

    [Fact]
    public void AMapReadsTheSameOnceItsComplete() => Assert.Equal(Read(VaalCity).Mods, Read(Finished).Mods);

    [Fact]
    public void NoListIsFoundWithoutTheMapsDetailsOrItsMods()
    {
        Assert.Null(Maps.Find([], Width));
        Assert.Null(Maps.Find([.. Passes(Slick)[0].Where(l => !l.Text.StartsWith("Monster Level"))], Width));
        Assert.Null(Maps.Find([.. Passes(Slick)[0].Where(l => l.Y is < 300 or > 1020)], Width));
        // The same text somewhere else in the window isn't the list.
        Assert.Null(Maps.Find([.. Passes(Slick)[0].Select(l => l with { X = l.X - 400 })], Width));
    }

    [Theory]
    [InlineData("AREA CONTAINS 2 ADDITIONAL RARE CHESTS")] // the first
    [InlineData("AREA HAS PATCHES")]
    [InlineData("100% MORE WAYSTONES")] // the last
    public void ALineNoRecognitionSawIsMissed(string start)
    {
        var read = Read(Slick, (_, t) => t.StartsWith(start) ? null : t);
        Assert.Single(read.Unsure);
        Assert.Equal(28, read.Mods.Count);
    }

    [Fact]
    public void ThePauseMenusListNeedsItsHeadingInTheCorner()
    {
        Assert.Null(Maps.Find([.. Passes(Paused)[0].Where(l => l.Text != "MAP MODIFIERS")], Width));
        Assert.Null(Maps.Find([.. Passes(Paused)[0].Select(l => l with { X = l.X + 400 })], Width));
        Assert.Null(Maps.Find([.. Passes(Paused)[0].Where(l => l.X > 100 || l.Y < 50)], Width));
    }

    [Theory]
    [InlineData("AREA CONTAINS 5 ADDITIONAL")] // the first
    [InlineData("20% MORE PACK")]
    public void AMissedLineOfThePauseMenusListIsReported(string start)
    {
        var read = Read(Paused, (_, t) => t.StartsWith(start) ? null : t);
        Assert.Single(read.Unsure);
        Assert.Equal(21, read.Mods.Count);
    }

    /// <summary>Nothing is under that list to say where it ends, so the screen is checked for one more line in the mods' blue.</summary>
    [Fact]
    public void AMissedLastLineOfThePauseMenusListIsReported()
    {
        static string? NoLast(int _, string t) => t.StartsWith("80% INCREASED TABLETS") ? null : t;
        var px = new byte[Width * 1440 * 4];
        Assert.Empty(Read(Paused, NoLast, new Frame(Width, 1440, px)).Unsure);
        for (int y = 604; y < 620; y++)
            for (int x = 40; x < 90; x++) (px[(y * Width + x) * 4], px[(y * Width + x) * 4 + 1], px[(y * Width + x) * 4 + 2]) = (100, 55, 60);
        Assert.Equal("the end of the list", Assert.Single(Read(Paused, NoLast, new Frame(Width, 1440, px)).Unsure));
        Assert.Empty(Read(Paused, frame: new Frame(Width, 1440, px)).Unsure);
    }

    [Fact]
    public void OneRecognitionAloneIsntEnough()
    {
        var read = Read(Slick, (pass, t) => pass > 0 && t.StartsWith("29% MORE") ? t.Replace("29", pass == 1 ? "28" : "20") : t);
        Assert.StartsWith("29% MORE", Assert.Single(read.Unsure));
        // Two against one is.
        Assert.Equal(Samples[Slick].Mods, Read(Slick, (pass, t) => pass == 0 ? t.Replace("29% MORE", "20% MORE") : t).Mods);
    }

    [Fact]
    public void APlusReadAsAFourIsUnsureNotFourHundred()
    {
        var read = Read(VaalCity, (_, t) => t.Replace("+35%", "435%"));
        Assert.Equal("435% MONSTER ELEMENTAL RESISTANCES", Assert.Single(read.Unsure));
        Assert.DoesNotContain(read.Mods, m => m.Contains("435"));
    }

    [Fact]
    public void AnUnknownLineIsReportedAndSlippedLettersArent()
    {
        Assert.Equal("MONSTERS SING 12% LOUDER", Assert.Single(Read(Slick, (_, t) => t.StartsWith("29% MORE") ? "MONSTERS SING 12% LOUDER" : t).Unsure));
        Assert.Empty(Read(VaalCity, (_, t) => t.Replace("EFFECTIVENESS", "EFFECTTVENESS")).Unsure);
    }

    /// <summary>Its first press in game was held back over these two lines, "+1" as "41" and "gain" as "CAIN".</summary>
    [Fact]
    public void OneSlippedLetterInAShortLineIsFineButALostSignIsnt()
    {
        Assert.Equal(Samples[Dim].Mods, Read(Dim, (_, t) => t.Replace("EXPERIENCE GAIN", "EXPERIENCE CAIN")).Mods);
        Assert.Equal("41 TO MONSTER LEVEL OF AREA", Assert.Single(Read(Dim, (_, t) => t.Replace("+1 TO", "41 TO")).Unsure));
    }

    [Fact]
    public void AnUnsureNameIsLeftOut()
    {
        var read = Read(Slick, (pass, t) => t == "Slick" ? $"Sl{pass}ck" : t);
        Assert.Null(read.Area);
        Assert.Equal(29, read.Mods.Count);
        Assert.Equal("Slick", Read(Slick, (_, t) => t.Replace("Level: 80", "Level: so")).Area);
    }
}
