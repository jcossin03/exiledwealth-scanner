namespace EwCapture.Core.Recognition;

/// <summary>One stack read off a slot. Open: the slot has no item of its own, so Item was told from its picture.</summary>
public sealed record SlotRead(int Slot, string? Item, int Count, double Confidence, bool Open = false);

/// <summary>A tab's stacks. Unnamed: how many in open slots had no picture that clearly fitted (they're left out).</summary>
public sealed record TabRead(TabMatch Tab, IReadOnlyList<SlotRead> Reads, int Unnamed = 0);

/// <summary>Identifies the special tab on screen and reads every slot's count.</summary>
public sealed class StashReader(LayoutSet layouts, IIconSource icons, CountReader counts)
{
    readonly TabMatcher _matcher = new(layouts, icons);
    readonly ItemNamer _namer = new(layouts, icons);

    /// <summary>The tab's reads, or null when the frame doesn't show a fixed tab we know.</summary>
    public TabRead? Read(Frame frame)
    {
        var f = frame.NormalisedTo1440();
        var tab = _matcher.Match(f);
        if (tab is null) return null;
        var slots = layouts.Layouts[tab.Layout].Slots;
        var each = new SlotRead?[slots.Length];
        Parallel.For(0, slots.Length, i =>
        {
            var s = slots[i];
            if (s.Item is null && !s.Open) return; // a crafting slot: gear, not a stack
            var c = counts.Read(f, (int)Math.Round(s.X + tab.OffsetX), (int)Math.Round(s.Y + tab.OffsetY));
            if (c is { Count: > 0 } r) each[i] = new SlotRead(i, s.Item, r.Count, r.Confidence, s.Open);
        });
        // Open slots one at a time: few hold anything, and naming one already uses every core.
        var reads = new List<SlotRead>();
        int unnamed = 0;
        foreach (var r in each.OfType<SlotRead>())
        {
            if (!r.Open) { reads.Add(r); continue; }
            var s = slots[r.Slot];
            if (_namer.Name(f, s.X + tab.OffsetX, s.Y + tab.OffsetY, s.W).Item is { } item) reads.Add(r with { Item = item });
            else unnamed++;
        }
        return new TabRead(tab, reads, unnamed);
    }
}
