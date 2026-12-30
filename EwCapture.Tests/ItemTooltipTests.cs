using System.Text.Json;
using EwCapture.Core.Recognition;

namespace EwCapture.Tests;

/// <summary>
/// Tooltips as Windows' OCR read them off real screenshots (tooltips.json: each line's text, box and colour; the
/// screenshots hold game art, so they aren't in the repository), matched to the game's texts of patch 1.0.1.2.2.
/// </summary>
public class ItemTooltipTests
{
    sealed record Tip(string Capture, JsonElement[][] Window, JsonElement[][][] Passes, string Text);

    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static T Load<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file)), Web)!;
    static readonly ItemTooltip Tooltips = new(Load<MapMods>("map-mods.json"));
    static readonly Dictionary<string, Tip> Tips = Load<Tip[]>("tooltips.json").ToDictionary(t => t.Capture);

    public static TheoryData<string> Captures => [.. Tips.Keys];

    const string Waystone = "7c7ba8c2", Corrupted = "4afe6833", Tablet = "0805420c", Unique = "bd52f992";

    static TextLine Line(JsonElement[] l) => new(l[0].GetString()!, l[1].GetDouble(), l[2].GetDouble(), l[3].GetDouble(), l[4].GetDouble());

    /// <summary>A black window with each line's box in its text's colour: all the reader takes from the picture.</summary>
    static Frame Painted(Tip tip)
    {
        const int w = 3440, h = 1440;
        var px = new byte[w * h * 4];
        foreach (var l in tip.Passes.SelectMany(p => p).Concat(tip.Window))
        {
            var (box, rgb) = (Line(l), Convert.FromHexString(l[5].GetString()!));
            for (int y = Math.Max(0, (int)box.Y); y < Math.Min(h, box.Y + box.H); y++)
                for (int x = Math.Max(0, (int)box.X); x < Math.Min(w, box.Right); x++)
                    (px[(y * w + x) * 4], px[(y * w + x) * 4 + 1], px[(y * w + x) * 4 + 2]) = (rgb[2], rgb[1], rgb[0]);
        }
        return new Frame(w, h, px);
    }

    /// <summary>Reads a sample, with every recognised line passed through <paramref name="change"/> (null drops it).</summary>
    static TooltipRead Read(string capture, Func<int, string, string?>? change = null)
    {
        var tip = Tips[capture];
        var spot = Tooltips.Find([.. tip.Window.Select(Line)]);
        Assert.NotNull(spot);
        var passes = tip.Passes.Select((p, i) => (IReadOnlyList<TextLine>)[.. p.Select(Line)
            .Select(l => (Line: l, Text: change is null ? l.Text : change(i, l.Text))).Where(l => l.Text is not null).Select(l => l.Line with { Text = l.Text! })]).ToList();
        return Tooltips.Read(Painted(tip), spot, passes);
    }

    [Theory, MemberData(nameof(Captures))]
    public void ReadsEverySampleInTheGamesOwnWords(string capture)
    {
        var read = Read(capture);
        Assert.Empty(read.Unsure);
        Assert.Equal(Tips[capture].Text, read.Text);
    }

    [Fact]
    public void ReadsTheSameItemTheSameTwice() => Assert.Equal(Read("e2017281").Text, Read("e71fab70").Text);

    [Fact]
    public void ACorruptedWaystoneHasItsPercentagesModsAndCorruption()
    {
        var read = Read(Corrupted);
        Assert.Equal(("Cabal Choice, Waystone (Tier 15)", 7), (read.Label, read.Mods));
        Assert.Contains("\nWaystone Drop Chance: +105% (augmented)\n", read.Text);
        Assert.Contains("\n-8% maximum Player Resistances\n", read.Text);
        Assert.EndsWith("\nCorrupted", read.Text);
    }

    [Fact]
    public void AUniquesFlavourTextIsntSent()
    {
        var text = Read(Unique).Text!;
        Assert.Contains("\nMap Bosses are Hunted by Azmeri Spirits\n--------\n(flavour text)\n", text);
        Assert.DoesNotContain("FOREST", text);
    }

    [Fact]
    public void ALineNoRecognitionCouldMatchIsReportedAndNothingIsSent()
    {
        var read = Read(Tablet, (_, t) => t.Contains("SHRINE") ? "MAP C0NTA1NS XN ADDXTXXNAL SHRXXE" : t);
        Assert.Null(read.Text);
        Assert.Equal("Celestial Challenge, Irradiated Tablet", read.Label);
        Assert.Equal(["MAP C0NTA1NS XN ADDXTXXNAL SHRXXE"], read.Unsure);
    }

    [Fact]
    public void ALineEveryRecognitionMissedLeavesAGapThatIsReported()
    {
        var read = Read(Tablet, (_, t) => t.Contains("SHRINE") ? null : t);
        Assert.Null(read.Text);
        Assert.Equal(["a line that couldn't be read"], read.Unsure);
    }

    [Fact]
    public void ANumberReadTwoWaysGoesByTheMajorityAndWithoutOneIsUnsure()
    {
        Assert.Contains("\n16% increased Experience gain in Map\n", Read(Tablet, (pass, t) => pass == 0 ? t.Replace("16%", "18%") : t).Text);
        var split = Read(Tablet, (pass, t) => !t.Contains("EXPERIENCE") ? t : pass == 0 ? t.Replace("16%", "18%") : pass == 1 ? t : null);
        Assert.Null(split.Text);
        Assert.Single(split.Unsure);
    }

    [Fact]
    public void APlusReadAsAFourIsUnsureNotFourHundred()
    {
        var read = Read(Waystone, (_, t) => t.Replace("+31%", "431%"));
        Assert.Null(read.Text);
        Assert.Equal(["431% MONSTER ELEMENTAL RESISTANCES"], read.Unsure);
    }

    [Fact]
    public void ANameWithASpaceInsideAWordIsStillTheSameName()
    {
        // Read off a real tablet as MYTHICAL ANTHEM, MYTH ANTHEM and MYTH ICAL ANTH EM.
        Assert.Contains("\nMythical Anthem\nBreach Tablet\n", Read("1b5c2ad4").Text);
        // Without one two-word reading there's no telling where the space goes; the name is reported once.
        var read = Read("1b5c2ad4", (_, t) => t.Contains("ANTH") ? "MYTH ICAL ANTHEM" : t);
        Assert.Null(read.Text);
        Assert.Equal(["MYTH ICAL ANTHEM"], read.Unsure);
    }

    [Fact]
    public void ALineOnlyOneRecognitionMadeOutAsksForAnother()
    {
        var read = Read(Tablet, (pass, t) => pass > 0 && t.Contains("SHRINE") ? null : t);
        Assert.NotNull(read.Text);
        Assert.True(read.Unchecked);
        Assert.False(Read(Tablet).Unchecked);
    }

    [Theory]
    [InlineData("EXPEDITIONS CONTAIN 1 VAAL RELIC IN MAP", "Expeditions contain 1 Vaal Relic in Map")]
    [InlineData("ABYSSAL MONSTERS HAVE 7% INCREASED EFFECTIVENESS FOR EACH CLOSED PIT, UP TO 100%", "Abyssal Monsters have 7% increased Effectiveness for each closed Pit, up to 100%")]
    [InlineData("MAP H4S 9O% INCREASED CHANCE TO CONTAIN SHRINES", null)]
    [InlineData("EXPEDITIONS CONTAIN 7 VAAL RELIC IN MAP", null)]
    public void ANumberInTheGamesOwnWordsHasToMatchToo(string seen, string? expected)
    {
        var read = Read(Tablet, (_, t) => t.Contains("SHRINE") ? seen : t);
        if (expected is null) Assert.Null(read.Text); else Assert.Contains($"\n{expected}\n", read.Text);
    }

    [Theory]
    [InlineData("WAYSTONE (TIER 15)")]   // an item's label on the ground: no "Can be used" line below it
    [InlineData("IRRADIATED TABLET")]
    [InlineData("UNCUT SKILL GEM (LEVEL 19)")]
    public void ANameAloneIsNoTooltip(string text) => Assert.Null(Tooltips.Find([new(text, 1000, 500, 220, 20), new("CAN BE USED IN A MAP DEVICE", 300, 700, 260, 18)]));

    [Fact]
    public void HalfATooltipIsWorthASecondLook()
    {
        Assert.True(Tooltips.Hinted([new("CAN BE USED IN A MAP DEVICE", 300, 700, 260, 18)]));
        Assert.True(Tooltips.Hinted([new("WAYSTONE (TIER 15)", 300, 400, 220, 20)]));
        Assert.False(Tooltips.Hinted([new("STASH", 300, 100, 90, 20), new("Tablets", 300, 140, 80, 18)]));
    }
}
