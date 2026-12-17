using EwCapture.Core.Recognition;

namespace EwCapture.Tests;

/// <summary>Naming an open slot's item by picture, on made-up pictures (real captures stay out of git).</summary>
public class ItemNamerTests
{
    const int Side = 64;
    const double X = 100.1, Y = 200.6, W = 70.2;

    /// <summary>A round picture with its own pattern, tinted: same seed and another tint is the same shape in another colour.</summary>
    static IconImage Picture(int seed, (double R, double G, double B) tint)
    {
        var rnd = new Random(seed);
        var blobs = Enumerable.Range(0, 12).Select(_ => (X: rnd.Next(Side), Y: rnd.Next(Side), R: rnd.Next(5, 14), V: rnd.NextDouble())).ToArray();
        var px = new byte[Side * Side * 4];
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                double v = 0.25;
                foreach (var b in blobs) if ((x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y) < b.R * b.R) v = b.V;
                int i = (y * Side + x) * 4;
                (px[i], px[i + 1], px[i + 2]) = ((byte)(255 * v * tint.R), (byte)(255 * v * tint.G), (byte)(255 * v * tint.B));
                px[i + 3] = (byte)((x - 32) * (x - 32) + (y - 32) * (y - 32) < 30 * 30 ? 255 : 0);
            }
        return new IconImage(Side, Side, px);
    }

    sealed class Icons(Dictionary<string, IconImage> all) : IIconSource { public IconImage? Get(string path) => all.GetValueOrDefault(path); }

    /// <summary>A dark blue slot with the picture drawn where the game draws it: 68 px wide, 2 px under the slot's top.</summary>
    static Frame Draw(IconImage icon, int dx = 0, int dy = 0)
    {
        const int w = 400, h = 400;
        var f = new byte[w * h * 4];
        for (int i = 0; i < f.Length; i += 4) (f[i], f[i + 1], f[i + 2], f[i + 3]) = (45, 10, 10, 255);
        for (int y = 0; y < 68; y++)
            for (int x = 0; x < 68; x++)
            {
                int s = (y * Side / 68 * Side + x * Side / 68) * 4, d = (((int)Y + 2 + dy + y) * w + (int)X + dx + x) * 4;
                if (icon.Rgba[s + 3] == 0) continue;
                (f[d], f[d + 1], f[d + 2]) = (icon.Rgba[s + 2], icon.Rgba[s + 1], icon.Rgba[s]);
            }
        return new Frame(w, h, f);
    }

    static readonly (double, double, double) Red = (1, 0.25, 0.2), Gold = (1, 0.8, 0.2), Grey = (0.8, 0.8, 0.8);
    static readonly Dictionary<string, IconImage> Pictures = new()
    {
        ["divine"] = Picture(1, Gold), ["iron-red"] = Picture(2, Red), ["iron-gold"] = Picture(2, Gold), ["hide"] = Picture(3, Grey), ["flux"] = Picture(4, Grey),
    };
    static LayoutSet Set() => new("v", "p", new() { ["Currency"] = new("Currency", [0, 0], [new Slot(0, 0, W, W, "Divine Orb", "divine"), new Slot(X, Y, W, W, null, null, Open: true)]) },
        [new("Crimson Iron", "iron-red"), new("Vermilion Gold", "iron-gold"), new("Scarlet Hide", "hide"), new("Flux (Level 1)", "flux"), new("Flux (Level 2)", "flux")]);

    [Theory]
    [InlineData("iron-red", "Crimson Iron")]
    [InlineData("iron-gold", "Vermilion Gold")] // the same shape: only the colour tells
    [InlineData("hide", "Scarlet Hide")]
    [InlineData("divine", "Divine Orb")] // an item with a slot of its own can sit in an open one too
    public void NamesTheItemAPixelEitherWay(string icon, string item)
    {
        var namer = new ItemNamer(Set(), new Icons(Pictures));
        foreach (var (dx, dy) in new[] { (0, 0), (1, 0), (0, -1), (-1, 1) })
            Assert.Equal(item, namer.Name(Draw(Pictures[icon], dx, dy), X, Y, W).Item);
    }

    [Fact]
    public void ItemsThatShareAPictureAreNotGuessed() =>
        Assert.Null(new ItemNamer(Set(), new Icons(Pictures)).Name(Draw(Pictures["flux"]), X, Y, W).Item);

    [Fact]
    public void AnItemWeDontKnowIsLeftOut() =>
        Assert.Null(new ItemNamer(Set(), new Icons(Pictures)).Name(Draw(Picture(99, Grey)), X, Y, W).Item);

    [Fact]
    public void APictureThatArrivesLaterIsUsedFromThenOn()
    {
        var some = new Dictionary<string, IconImage>(Pictures);
        some.Remove("hide");
        var namer = new ItemNamer(Set(), new Icons(some));
        Assert.Null(namer.Name(Draw(Pictures["hide"]), X, Y, W).Item);
        some["hide"] = Pictures["hide"];
        Assert.Equal("Scarlet Hide", namer.Name(Draw(Pictures["hide"]), X, Y, W).Item);
    }

    [Fact]
    public void NoPicturesNoName() => Assert.Null(new ItemNamer(Set(), new Icons([])).Name(Draw(Pictures["hide"]), X, Y, W).Item);

    [Fact]
    public void LayoutsFromBeforeOpenItemsStillParse()
    {
        var set = LayoutSet.Parse("""{"version":"v","patch":"p","layouts":{"Currency":{"label":"Currency","offset":[1,-1],"slots":[{"x":1,"y":2,"w":3,"h":3,"item":null,"icon":null}]}}}""");
        Assert.Null(set.Open);
        Assert.False(set.Layouts["Currency"].Slots[0].Open);
    }
}
