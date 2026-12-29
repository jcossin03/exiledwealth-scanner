using EwCapture.Core;
using EwCapture.Core.Recognition;

namespace EwCapture;

/// <summary>One press of the read key: the screen copy it made, when, and who to tell how it went.</summary>
/// <param name="Items">The copy is of the whole window and the server takes items: look for a tooltip first.</param>
/// <param name="Maps">And it takes a map's mod list: look for that next.</param>
/// <param name="Done">Whether something was read, and the line that says so. Called once, on the UI thread.</param>
sealed record Press(Frame Screen, DateTimeOffset At, bool Items, bool Maps, Action<bool, string> Done);

/// <summary>
/// Reads the waystone or tablet being hovered, or else the map's mod list, or else the open special tab, when the player presses
/// the hotkey, from the one screen copy that press made. GGG's developer docs (checked 2026-11-14): "Reading from the screen or
/// clipboard may only be performed once per manual key press." So there is no timer, and a
/// press is never turned into a second copy. It never presses keys or clicks.
/// </summary>
sealed class TabReader
{
    readonly SnapshotQueue _queue;
    readonly IconCache _icons;
    readonly Action<string> _log;
    readonly Action _queued;
    readonly Action<DateTimeOffset, string> _item;
    readonly Action<DateTimeOffset, MapListRead> _map;
    readonly TabNamer _namer = new();
    readonly CountReader _counts = CountReader.FromEmbedded();
    LayoutSet? _layouts;
    StashReader? _reader;
    GemReader? _gems;
    ItemTooltip? _tooltips;
    MapList? _maps;
    // Presses made while one is being read wait here with their copies, some 6 to 20 MB each.
    readonly PressQueue<Press> _presses;

    /// <summary>True while any press is being read or waiting to be.</summary>
    public bool Busy => _presses.Busy;

    /// <summary>
    /// Too many presses are waiting to take another. Check it before copying the screen: a press that
    /// can't be read shouldn't make a copy.
    /// </summary>
    public bool Full => _presses.Full;

    /// <summary>True once slot maps are loaded (fresh or cached): without them a press can't read a tab.</summary>
    public bool Ready => _layouts is not null;

    /// <param name="queued">A snapshot was queued: time to upload. Called from the read, on the thread that started it.</param>
    /// <param name="item">A waystone or tablet was read: when, and its text.</param>
    /// <param name="map">A map's mod list was read whole: when, and the list.</param>
    public TabReader(SnapshotQueue queue, IconCache icons, Action<string> log, Action queued, Action<DateTimeOffset, string> item, Action<DateTimeOffset, MapListRead> map)
    {
        (_queue, _icons, _log, _queued, _item, _map) = (queue, icons, log, queued, item, map);
        _presses = new PressQueue<Press>(maxWaiting: 5, ReadAsync);
    }

    public void UseLayouts(LayoutSet layouts)
    {
        _layouts = layouts;
        _reader = new StashReader(layouts, _icons, _counts);
        _gems = new GemReader(layouts, _icons);
        _tooltips = layouts.MapMods is { } mods ? new ItemTooltip(mods) : null;
        _maps = layouts.MapMods?.Area is { } area ? new MapList(area) : null;
    }

    /// <summary>Read a press's copy now, or after the presses before it. False when <see cref="Full"/>.</summary>
    public bool Read(Press press) => _presses.Add(press);

    /// <summary>Reads one press and says how it went, whatever happens: never throws.</summary>
    async Task ReadAsync(Press press)
    {
        (bool Ok, string Text) result;
        try
        {
            // Scaled once, for the tooltip and the tab alike. Without items the copy is only the stash side.
            if (press.Items && press.Screen.Height != 1440) press = press with { Screen = await Task.Run(() => press.Screen.NormalisedTo1440(int.MaxValue)) };
            if (await ReadItem(press) is { } item) { press.Done(item.Ok, item.Text); return; }
            result = await ReadTab(press);
        }
        catch (Exception e) { _log($"read failed: {e}"); result = (false, "Couldn't read that: the log says why"); }
        press.Done(result.Ok, result.Text);
        if (result.Ok) _queued();
    }

    /// <summary>
    /// The waystone or tablet whose tooltip is up, wherever it is (stash, inventory, map device), or else the mod list of
    /// the map the player is in. Null when there's neither and the press is for the stash. A gem's or currency's tooltip
    /// is none of these.
    /// </summary>
    async Task<(bool Ok, string Text)?> ReadItem(Press press)
    {
        if (!press.Items || _tooltips is not { } tooltips || TabNameReader.Engine is not { } engine) return null;
        var window = await TooltipReader.WindowAsync(engine, press.Screen);
        if (await TooltipReader.ReadAsync(engine, press.Screen, window, tooltips) is not { } read)
            return press.Maps && _maps is { } maps && await TooltipReader.ReadMapAsync(engine, press.Screen, window, maps) is { } map ? MapRead(press, map) : null;
        if (read.Text is null)
        {
            // Half an item would count as a different one, so it isn't sent.
            _log($"item not sent: {read.Label}: unsure of {string.Join("; ", read.Unsure)}");
            return (false, $"{read.Label}: couldn't read {(read.Unsure.Count == 1 ? $"\"{read.Unsure[0]}\"" : $"{read.Unsure.Count} lines")}. Press again");
        }
        _item(press.At, read.Text);
        var text = $"{read.Label}: {read.Mods} mod{(read.Mods == 1 ? "" : "s")}";
        _log($"read {text}");
        return (true, text);
    }

    (bool Ok, string Text) MapRead(Press press, MapListRead read)
    {
        var name = read.Area ?? "Map";
        if (read.Unsure.Count > 0)
        {
            // Part of a list would pass for a map with fewer mods, so it isn't sent.
            _log($"map not sent: {name}: unsure of {string.Join("; ", read.Unsure)}");
            return (false, $"{name}: couldn't read {(read.Unsure.Count == 1 ? $"\"{read.Unsure[0]}\"" : $"{read.Unsure.Count} lines")}. Press again");
        }
        _map(press.At, read);
        var text = $"{name}: {read.Mods.Count} map mod{(read.Mods.Count == 1 ? "" : "s")}";
        _log($"read {text}");
        return (true, text);
    }

    async Task<(bool Ok, string Text)> ReadTab(Press press)
    {
        // This press's slot maps, even if newer ones arrive while it's read.
        if (_reader is not { } reader || _layouts is not { } layouts || _gems is not { } gems) return (false, "Not ready yet: the tab layouts haven't loaded");
        // The pixel work runs off the UI thread, so the tray stays responsive. It reads only the copy this
        // press made. Naming, queueing and the status come back to the caller's thread (the UI thread):
        // TabNamer isn't thread-safe, and SnapshotQueue relies on Enqueue and SyncAsync sharing one thread.
        var (frame, open, read, headings, uncovered) = await Task.Run(() =>
        {
            var frame = press.Screen.NormalisedTo1440();
            // The stash-open check looks at the same copy: its underline row sits at 1440p row
            // UnderlineRow, and this frame starts at row 0.
            if (!TabStrip.StashOpen(frame, top: 0)) return (frame, false, (TabRead?)null, (IReadOnlyList<GemHeading>?)null, false);
            var read = reader.Read(frame);
            // No fixed tab: perhaps the Gem tab, which lists its gems under level headings.
            var headings = read is null ? gems.Headings(frame) : null;
            return (frame, true, read, headings, (read is not null || headings is not null) && TabStrip.StripUncovered(frame));
        });
        if (!open) return (false, "The stash isn't open");
        if (read is null && headings is not null) return await ReadGems(press, frame, headings, uncovered, gems, layouts);
        if (read is null) return (false, "No special tab recognised on screen");
        var label = layouts.Layouts[read.Tab.Layout].Label;
        var name = _namer.Choose(read.Tab.Layout, label, uncovered, uncovered ? await TabNameReader.ReadAsync(frame) : null);
        if (name is null) return (false, "A tooltip covers the tab name: move the mouse off it and press again");

        var snap = Snapshot.From(read, name, App.ToolVersion, layouts.Patch, press.At);
        _queue.Enqueue(snap);
        // A stack in a free slot that no item picture clearly fitted is left out, and the note says so.
        var stacks = $"{snap.Reads.Length} stacks" + (read.Unnamed > 0 ? $", {read.Unnamed} not recognised" : "");
        var summary = $"{label} \"{name}\": {stacks}";
        _log($"read {summary} (score {read.Tab.Score:F2})");
        // Most tabs keep their default name: "Currency: 42 stacks" says it once.
        return (true, name == label ? $"{label}: {stacks}" : summary);
    }

    /// <summary>
    /// A Gem tab press: each heading's level read off the same copy, then the uncut gems under the headings on screen
    /// whole. The list scrolls, so a press says which levels it vouches for and the site keeps the rest.
    /// </summary>
    async Task<(bool Ok, string Text)> ReadGems(Press press, Frame frame, IReadOnlyList<GemHeading> headings, bool uncovered, GemReader gems, LayoutSet layouts)
    {
        const string label = "Gems";
        // Downloaded when the layouts arrive; until the uncut ones are, every gem is unsure and the read would vouch for
        // nothing. (Lineage gems are left out while any of theirs is missing: GemReader.Read.)
        if ((layouts.Gems ?? []).Any(g => g.Icon is not null && !GemReader.IsLineage(g.Item) && _icons.Get(g.Icon) is null))
        {
            _log("read Gems: gem pictures not downloaded yet");
            return (false, "Gems: still downloading gem pictures: press again in a moment");
        }
        var levels = new List<int?>();
        foreach (var h in headings) levels.Add(await TabNameReader.ReadLevelAsync(frame, h));
        var read = await Task.Run(() => gems.Read(frame, headings, levels));
        if (read is null)
        {
            _log($"read Gems: nothing vouched for; headings read as {string.Join(", ", levels.Select(l => l?.ToString() ?? "?"))}");
            return (false, "Gems: no level heading was readable whole: scroll a little and press again");
        }
        var name = _namer.Choose(Snapshot.GemLayout, label, uncovered, uncovered ? await TabNameReader.ReadAsync(frame) : null);
        if (name is null) return (false, "A tooltip covers the tab name: move the mouse off it and press again");

        var snap = Snapshot.FromGems(read, name, App.ToolVersion, layouts.Patch, press.At);
        _queue.Enqueue(snap);
        int counted = read.Counts.Sum(c => c.Count);
        var range = (read.Levels.Count == 1 ? "level " : "levels ") + GemRead.Spans(read.Levels);
        _log($"read Gems \"{name}\": {counted} uncut gems at {range}, {read.Unnamed} other gems");
        return (true, $"Gems: {counted} uncut at {range}");
    }
}
