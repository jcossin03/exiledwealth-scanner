using System.Text.RegularExpressions;

namespace EwCapture.Core.Recognition;

/// <summary>
/// Every line a waystone or tablet tooltip can show, from the game data (tools/layouts/map-mods.mjs on the site).
/// A number is "#", with a "+" before it where the game writes one.
/// </summary>
public sealed record MapMods(string Version, string Patch, string[] Tablets, string[] Waystone, string[] Tablet);

/// <summary>One line of recognised text and where it sits, in 1440p window pixels.</summary>
public readonly record struct TextLine(string Text, double X, double Y, double W, double H)
{
    public double MidX => X + W / 2;
    public double MidY => Y + H / 2;
    public double Right => X + W;
}

/// <summary>Where a tooltip is, and what its name line says it is: "Waystone (Tier 15)" or "Irradiated Tablet".</summary>
public sealed record TooltipSpot(string Base, bool Waystone, double MidX, double BaseY, int X, int Y, int W, int H);

/// <summary>
/// A tooltip as read. <paramref name="Text"/> is the item in the game's own copy format, or null when any line was
/// unsure: a part-read item would count as a different one. <paramref name="Unsure"/> says which lines.
/// <paramref name="Unchecked"/>: some line was made out by one recognition only, so another one is worth making.
/// </summary>
public sealed record TooltipRead(string Label, string? Text, int Mods, IReadOnlyList<string> Unsure, bool Unchecked = false);

/// <summary>
/// Reads a waystone's or tablet's tooltip from recognised text. Tooltips are in small capitals, so upper and lower
/// case are lost and a letter can slip: each line is matched to the game's own texts, and only its numbers come from
/// the recognition. The same tooltip is recognised more than once at different sizes, and a line counts only when no
/// two of them disagree. A line with no sure match is reported, never guessed.
/// </summary>
public sealed partial class ItemTooltip
{
    /// <summary>The percentages and counts under a waystone's name; true when it's a percentage.</summary>
    static readonly (string Name, bool Percent)[] Props =
    [
        ("Monster Level", false), ("Revives Available", false), ("Item Rarity", true), ("Pack Size", true),
        ("Monster Rarity", true), ("Monster Effectiveness", true), ("Waystone Drop Chance", true),
    ];
    // At 1440p, a tooltip's rows are 30 px apart, and 40 to 50 across a divider. More than this, and a row was missed.
    const double RowGap = 57;
    /// <summary>A tooltip's lines are centred: this far off its middle, a line belongs to something else.</summary>
    const double OffCentre = 16;

    readonly MapMods _mods;
    readonly Dictionary<string, string> _waystone, _tablet;

    public ItemTooltip(MapMods mods)
    {
        _mods = mods;
        (_waystone, _tablet) = (Keyed(mods.Waystone), Keyed(mods.Tablet));
        static Dictionary<string, string> Keyed(string[] lines)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            // Some have a number of their own: "up to 100%", "contain 1 Vaal Relic".
            foreach (var l in lines) d.TryAdd(Key(Number().Replace(l, "#")), l);
            return d;
        }
    }

    [GeneratedRegex(@"WAYSTONE\W*T?\W*IER\W*(\d{1,2})\b")] private static partial Regex WaystoneTier();
    [GeneratedRegex(@"[+-]?\s?\d+(?:\.\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"#|\d+(?:\.\d+)?")] private static partial Regex Slot();
    // "17%" often comes back as "170/0": a percent sign read as a nought, a slash and a nought.
    [GeneratedRegex(@"(?<=\d)\s?[0O]\s?/\s?[0O](?![0-9])")] private static partial Regex BrokenPercent();

    static string Clean(string s) => BrokenPercent().Replace(s.ToUpperInvariant().Replace('–', '-').Replace('—', '-'), "%");

    /// <summary>Letters, "%" and "#" only: what's compared. Spaces go too, as recognition splits and joins words.</summary>
    static string Key(string s) => new([.. s.ToUpperInvariant().Where(c => char.IsAsciiLetterUpper(c) || c is '%' or '#')]);

    /// <summary>
    /// The waystone or tablet tooltip in the whole window's text, or null. The name line alone isn't enough (an item on
    /// the ground is labelled the same way): the "Can be used in a Map Device" line has to sit centred below it.
    /// </summary>
    public TooltipSpot? Find(IReadOnlyList<TextLine> window)
    {
        foreach (var line in window)
        {
            if (BaseOf(line.Text) is not { } item) continue;
            var foot = window.Where(l => l.Y > line.Y && l.Y - line.Y < 1100 && Math.Abs(l.MidX - line.MidX) < 60 && IsFooter(l.Text))
                .OrderBy(l => l.Y).Cast<TextLine?>().FirstOrDefault();
            if (foot is not { } f) continue;
            var centred = window.Where(l => l.Y >= line.Y - 45 && l.Y <= f.Y + 45 && Math.Abs(l.MidX - line.MidX) < OffCentre * 2).ToList();
            double half = Math.Min(640, Math.Max(330, centred.Max(l => l.W / 2) + 60));
            int x = (int)Math.Max(0, line.MidX - half), y = (int)Math.Max(0, line.Y - 48);
            return new(item.Base, item.Waystone, line.MidX, line.MidY, x, y, (int)(line.MidX + half) - x, (int)(f.Y + f.H + 6) - y);
        }
        return null;
    }

    /// <summary>Half of a tooltip was made out, its name line or its last: worth another look at the window.</summary>
    public bool Hinted(IReadOnlyList<TextLine> window) => window.Any(l => IsFooter(l.Text) || BaseOf(l.Text) is not null);

    static bool IsFooter(string text) => Key(text).StartsWith("CANBEUSED", StringComparison.Ordinal);

    /// <summary>What a name line says the item is. A magic item's has its modifiers' names around it.</summary>
    (string Base, bool Waystone)? BaseOf(string text)
    {
        var s = Clean(text);
        if (WaystoneTier().Match(s) is { Success: true } m && int.Parse(m.Groups[1].Value) is >= 1 and <= 16 and var tier) return ($"Waystone (Tier {tier})", true);
        var key = Key(s);
        foreach (var t in _mods.Tablets) if (key.Contains(Key(t), StringComparison.Ordinal)) return (t, false);
        return null;
    }

    enum Kind { Name, Category, Prop, Mod, Corrupted, Footer, Unknown }

    /// <summary>One row in one recognition: what it was taken for, and the exact text that goes in the item.</summary>
    sealed record Row(double Y, Kind Kind, string Text, string Raw, TextLine Box);

    /// <summary>
    /// The item, from two or more recognitions of the spot. <paramref name="frame"/> is the 1440p window they were made
    /// from: a line's colour tells a modifier (blue) from flavour text, and the name's colour is the item's rarity.
    /// </summary>
    public TooltipRead Read(Frame frame, TooltipSpot spot, IReadOnlyList<IReadOnlyList<TextLine>> passes)
    {
        var unsure = new List<string>();
        var slots = new List<List<Row>>();
        foreach (var row in passes.SelectMany(p => RowsOf(p, spot)).OrderBy(r => r.Y))
            if (slots.Count > 0 && row.Y - slots[^1].Average(r => r.Y) < 13) slots[^1].Add(row); else slots.Add([row]);

        var rarity = RarityOf(frame, spot, slots);
        var props = new List<string>();
        var mods = new List<string>();
        string? name = null;
        bool corrupted = false, footer = false, single = false, nameSeen = false;
        double last = spot.BaseY;
        for (int i = 0; i < slots.Count && !footer; i++)
        {
            var slot = slots[i];
            double y = slot.Average(r => r.Y);
            var known = slot.Where(r => r.Kind != Kind.Unknown).ToList();
            // Something behind the tooltip, seen once: not a row of it.
            if (known.Count == 0 && slot.Count < 2 && !IsBlue(frame, slot[0].Box)) continue;
            if (y > spot.BaseY + 13 && y - last > RowGap) unsure.Add("a line that couldn't be read");
            last = Math.Max(last, y);
            if (known.Count == 0)
            {
                // A long modifier wraps: try it with the row after.
                if (i + 1 < slots.Count && Wrapped(slot, slots[i + 1], spot) is { } joined)
                {
                    mods.Add(joined);
                    last = slots[++i].Average(r => r.Y);
                }
                // A unique's flavour text isn't blue, and the site has no use for it.
                else if (rarity != "Unique" || IsBlue(frame, slot[0].Box)) unsure.Add(slot[0].Raw);
                continue;
            }
            single |= known.Count == 1 && known[0].Kind is (Kind.Name or Kind.Prop or Kind.Mod);
            if (known.All(r => r.Kind == Kind.Name))
            {
                nameSeen = true;
                name = NameOf(known, rarity);
                if (name is null) unsure.Add(known[0].Raw);
                continue;
            }
            var said = known.Select(r => (r.Kind, r.Text)).Distinct().ToList();
            if (said.Count > 1)
            {
                // Two against one is sure enough; one against one isn't.
                var best = known.GroupBy(r => (r.Kind, r.Text)).OrderByDescending(g => g.Count()).ToList();
                if (best[0].Count() == best[1].Count()) { unsure.Add(known[0].Raw); continue; }
                said = [best[0].Key];
            }
            switch (said[0].Kind)
            {
                case Kind.Name: (name, nameSeen) = (said[0].Text, true); break;
                case Kind.Prop: props.Add(said[0].Text); break;
                case Kind.Mod: mods.Add(said[0].Text); break;
                case Kind.Corrupted: corrupted = true; break;
                case Kind.Footer: footer = true; break;
            }
        }
        if (!footer) unsure.Add("the end of the tooltip");
        if (rarity is null) unsure.Add("its rarity");
        if (rarity is "Rare" or "Unique" && !nameSeen) unsure.Add("its name");
        if (spot.Waystone && props.Count == 0) unsure.Add("the lines under its name");
        // Every tablet says what it adds to a map and how many uses are left.
        if (!spot.Waystone && !mods.Any(m => m.EndsWith(" remaining", StringComparison.Ordinal))) unsure.Add("its uses");

        var label = name is null || rarity is not ("Rare" or "Unique") ? spot.Base : $"{name}, {spot.Base}";
        if (unsure.Count > 0) return new(label, null, mods.Count, unsure, true);
        return new(label, Compose(spot, rarity!, name, props, mods, corrupted), mods.Count(m => !IsImplicit(m, mods)), unsure, single);
    }

    /// <summary>
    /// The name most recognitions agree on, or null. Names aren't in the game's texts we match to, and recognition can
    /// put a space inside a word ("MYTH ICAL ANTHEM"), so they're compared by their letters. A rare's is always two
    /// words, which settles where the space goes.
    /// </summary>
    static string? NameOf(List<Row> rows, string? rarity)
    {
        var best = rows.GroupBy(r => Key(r.Text)).OrderByDescending(g => g.Count()).ToList();
        if (best.Count > 1 && best[0].Count() == best[1].Count()) return null;
        return best[0].Select(r => r.Text).Where(t => rarity != "Rare" || t.Count(c => c == ' ') == 1)
            .GroupBy(t => t).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
    }

    // A tablet's first two lines come with its type: "Adds Irradiated to a Map", "10 uses remaining".
    static int ImplicitLines(List<string> mods) => mods.FindIndex(m => m.EndsWith(" remaining", StringComparison.Ordinal)) + 1;
    static bool IsImplicit(string mod, List<string> mods) => mods.IndexOf(mod) < ImplicitLines(mods);

    /// <summary>The item as the game's own Ctrl+C text would have it, less what a tooltip doesn't show (item level, tiers).</summary>
    static string Compose(TooltipSpot spot, string rarity, string? name, List<string> props, List<string> mods, bool corrupted)
    {
        const string sep = "--------";
        var o = new List<string> { spot.Waystone ? "Item Class: Waystones" : "Item Class: Tablet", $"Rarity: {rarity}" };
        if (rarity is "Rare" or "Unique") o.Add(name!);
        o.Add(spot.Base);
        void Section(IEnumerable<string> lines) { var l = lines.ToList(); if (l.Count > 0) { o.Add(sep); o.AddRange(l); } }
        Section(props);
        int own = ImplicitLines(mods);
        Section(mods.Take(own));
        Section(mods.Skip(own));
        // The site takes a unique's last section for its flavour text, so there always has to be one.
        if (rarity == "Unique") Section(["(flavour text)"]);
        Section([spot.Waystone
            ? "Can be used in a Map Device, allowing you to enter a Map. Waystones can only be used once."
            : "Can be used in a personal Map Device to add modifiers to a Map."]);
        if (corrupted) Section(["Corrupted"]);
        return string.Join('\n', o);
    }

    /// <summary>One recognition's lines as the tooltip's rows: a row's parts joined, and anything off its middle dropped.</summary>
    IEnumerable<Row> RowsOf(IReadOnlyList<TextLine> lines, TooltipSpot spot)
    {
        var rows = new List<List<TextLine>>();
        foreach (var l in lines.OrderBy(l => l.MidY))
            if (rows.Count > 0 && l.MidY - rows[^1].Average(r => r.MidY) < 11) rows[^1].Add(l); else rows.Add([l]);
        foreach (var row in rows)
        {
            row.Sort((a, b) => a.X.CompareTo(b.X));
            // A property's label and number are often two lines, and the number can go missing.
            if (spot.Waystone && Property(row, spot) is { } prop) { yield return prop; continue; }
            TextLine? best = null;
            for (int a = 0; a < row.Count; a++)
                for (int b = a; b < row.Count; b++)
                {
                    var part = row.GetRange(a, b - a + 1);
                    var x = part[0].X;
                    var joined = new TextLine(string.Join(' ', part.Select(p => p.Text)), x, part.Min(p => p.Y), part[^1].Right - x, part.Max(p => p.H));
                    if (Math.Abs(joined.MidX - spot.MidX) <= OffCentre && (best is null || joined.W > best.Value.W)) best = joined;
                }
            if (best is { } line) yield return Classify(line, spot);
        }
    }

    Row Classify(TextLine line, TooltipSpot spot)
    {
        Row As(Kind kind, string text) => new(line.MidY, kind, text, line.Text, line);
        var key = Key(line.Text);
        if (Math.Abs(line.MidY - spot.BaseY) < 13)
            return BaseOf(line.Text) is { } b && b.Base == spot.Base ? As(Kind.Category, spot.Base) : As(Kind.Unknown, line.Text);
        if (line.MidY < spot.BaseY) return As(Kind.Name, TitleCase(line.Text));
        if (IsFooter(line.Text)) return As(Kind.Footer, "");
        if (key == "CORRUPTED") return As(Kind.Corrupted, "");
        if (!spot.Waystone && key == "TABLET") return As(Kind.Category, "Tablet");
        return Mod(line.Text, spot) is { } mod ? As(Kind.Mod, mod) : As(Kind.Unknown, line.Text);
    }

    static Row? Property(List<TextLine> row, TooltipSpot spot)
    {
        for (int i = 0; i < row.Count; i++)
        {
            var key = Key(row[i].Text.Split(':')[0]);
            foreach (var (name, percent) in Props)
            {
                if (Distance(key, Key(name), 1) > 1) continue;
                // The label starts left of the tooltip's middle: the same words elsewhere on the row aren't it.
                if (row[i].X > spot.MidX || spot.MidX - row[i].X > 330) continue;
                var rest = row[i].Text.Split(':', 2) is [_, var after] ? after : "";
                var part = row[i];
                if (string.IsNullOrWhiteSpace(rest) && i + 1 < row.Count && row[i + 1].X - row[i].Right < 60) { rest = row[i + 1].Text; part = row[i + 1]; }
                var value = Clean(rest).Replace(" ", "").Trim('.', ',');
                var raw = $"{name}: {rest.Trim()}";
                if (!percent) value = value.Replace('O', '0');
                bool ok = percent ? Regex.IsMatch(value, @"^[+-]?\d{1,3}%$") : Regex.IsMatch(value, @"^\d{1,3}$");
                if (!ok) return new(row[i].MidY, Kind.Unknown, raw, raw, row[i]);
                if (percent && value[0] is not ('+' or '-')) value = "+" + value;
                return new(row[i].MidY, Kind.Prop, $"{name}: {value}{(name == "Monster Level" ? "" : " (augmented)")}", raw, part);
            }
        }
        return null;
    }

    /// <summary>The line as the game words it, with the numbers read; null when no text of the game's is surely it.</summary>
    string? Mod(string raw, TooltipSpot spot)
    {
        var s = Clean(raw);
        var numbers = Number().Matches(s).Select(m => m.Value.Replace(" ", "")).ToList();
        var key = Key(Number().Replace(s, "#"));
        if (key.Length < 5) return null;
        var texts = spot.Waystone ? _waystone : _tablet;
        if (!texts.TryGetValue(key, out var text))
        {
            // A slipped letter or two in a long line is fine, as long as nothing else the game says is as close.
            int allowed = Math.Max(1, key.Length / 14), best = allowed + 1, next = best + 1;
            foreach (var (k, t) in texts)
            {
                if (k.Count(c => c == '#') != numbers.Count) continue;
                int d = Distance(key, k, next);
                if (d < best) (next, best, text) = (best, d, t); else if (d < next) next = d;
            }
            if (text is null || best > allowed || next <= best + 1) return null;
        }
        var slots = Slot().Matches(text);
        if (slots.Count != numbers.Count) return null;
        var o = new System.Text.StringBuilder();
        int from = 0;
        for (int n = 0; n < slots.Count; n++)
        {
            var v = numbers[n].TrimStart('+');
            if (slots[n].Value != "#" && slots[n].Value != v) return null; // the game's own number, misread
            o.Append(text, from, slots[n].Index - from);
            // Where the game always writes a sign, a number without one has it misread: "+35%" comes back as "435%".
            if (o.Length > 0 && o[^1] == '+' && numbers[n][0] is not ('+' or '-')) return null;
            if (v[0] == '-' && o.Length > 0 && o[^1] == '+') o.Length--;
            o.Append(v);
            from = slots[n].Index + slots[n].Length;
        }
        return o.Append(text, from, text.Length - from).ToString();
    }

    string? Wrapped(List<Row> first, List<Row> second, TooltipSpot spot)
    {
        if (second.Any(r => r.Kind != Kind.Unknown) || second.Average(r => r.Y) - first.Average(r => r.Y) > 36) return null;
        var read = first.SelectMany(a => second.Select(b => Mod(a.Raw + " " + b.Raw, spot))).Where(m => m is not null).Distinct().ToList();
        return read.Count == 1 ? read[0] : null;
    }

    static string TitleCase(string s)
    {
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select((w, i) => i > 0 && w.ToLowerInvariant() is "of" or "the" or "and" or "to" or "in" or "a" && i > 0
            ? w.ToLowerInvariant() : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
    }

    // ---- colours ----

    /// <summary>The average colour of a line's lit pixels: its text, not the panel behind it.</summary>
    public static (double R, double G, double B) TextColour(Frame f, TextLine l)
    {
        double r = 0, g = 0, b = 0; int n = 0;
        for (int y = Math.Max(0, (int)l.Y); y < Math.Min(f.Height, l.Y + l.H); y++)
            for (int x = Math.Max(0, (int)l.X); x < Math.Min(f.Width, l.Right); x++)
            {
                int i = (y * f.Width + x) * 4;
                if (Math.Max(f.Bgra[i], Math.Max(f.Bgra[i + 1], f.Bgra[i + 2])) < 150) continue;
                b += f.Bgra[i]; g += f.Bgra[i + 1]; r += f.Bgra[i + 2]; n++;
            }
        return n == 0 ? (0, 0, 0) : (r / n, g / n, b / n);
    }

    static bool IsBlue(Frame f, TextLine l) => TextColour(f, l) is var c && c.B > c.R + 40;

    /// <summary>The name line's colour: white, blue, yellow or orange. Null when it's none of them.</summary>
    static string? RarityOf(Frame f, TooltipSpot spot, List<List<Row>> slots)
    {
        var line = slots.SelectMany(s => s).Where(r => Math.Abs(r.Y - spot.BaseY) < 13).Select(r => (TextLine?)r.Box).FirstOrDefault();
        if (line is not { } l) return null;
        var (r, g, b) = TextColour(f, l);
        if (r == 0 && g == 0 && b == 0) return null;
        if (b > r + 40) return "Magic";
        if (r > b + 50) return g > r * 0.8 ? "Rare" : "Unique";
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 40 ? "Normal" : null;
    }

    /// <summary>Edits between two strings, or more than <paramref name="limit"/> as soon as it's known to be.</summary>
    static int Distance(string a, string b, int limit)
    {
        if (Math.Abs(a.Length - b.Length) > limit) return limit + 1;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            int low = i;
            for (int j = 1; j <= b.Length; j++)
            {
                cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                low = Math.Min(low, cur[j]);
            }
            if (low > limit) return limit + 1;
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
