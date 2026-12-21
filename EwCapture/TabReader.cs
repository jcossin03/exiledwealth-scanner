using EwCapture.Core;
using EwCapture.Core.Recognition;

namespace EwCapture;

/// <summary>One press of the read key: the screen copy it made, when, and who to tell how it went.</summary>
/// <param name="Done">Whether a tab was read, and the line that says so. Called once, on the UI thread.</param>
sealed record Press(Frame Screen, DateTimeOffset At, Action<bool, string> Done);

/// <summary>
/// Reads the open special tab when the player presses the hotkey, from the one screen copy
/// that press made. GGG's developer docs (checked 2026-11-14): "Reading from the screen or
/// clipboard may only be performed once per manual key press." So there is no timer, and a
/// press is never turned into a second copy. It never presses keys or clicks.
/// </summary>
sealed class TabReader
{
    readonly SnapshotQueue _queue;
    readonly IconCache _icons;
    readonly Action<string> _log;
    readonly Action _queued;
    readonly TabNamer _namer = new();
    readonly CountReader _counts = CountReader.FromEmbedded();
    LayoutSet? _layouts;
    StashReader? _reader;
    GemReader? _gems;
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
    public TabReader(SnapshotQueue queue, IconCache icons, Action<string> log, Action queued)
    {
        (_queue, _icons, _log, _queued) = (queue, icons, log, queued);
        _presses = new PressQueue<Press>(maxWaiting: 5, ReadAsync);
    }

    public void UseLayouts(LayoutSet layouts)
    {
        _layouts = layouts;
        _reader = new StashReader(layouts, _icons, _counts);
        _gems = new GemReader(layouts, _icons);
    }

    /// <summary>Read a press's copy now, or after the presses before it. False when <see cref="Full"/>.</summary>
    public bool Read(Press press) => _presses.Add(press);

    /// <summary>Reads one press and says how it went, whatever happens: never throws.</summary>
    async Task ReadAsync(Press press)
    {
        (bool Ok, string Text) result;
        try { result = await ReadTab(press); }
        catch (Exception e) { _log($"read failed: {e}"); result = (false, "Couldn't read that tab: the log says why"); }
        press.Done(result.Ok, result.Text);
        if (result.Ok) _queued();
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
