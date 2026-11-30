using EwCapture.Core;
using EwCapture.Core.Recognition;

namespace EwCapture;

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
    readonly Action<string> _status;
    readonly Action _queued;
    readonly TabNamer _namer = new();
    readonly CountReader _counts = CountReader.FromEmbedded();
    LayoutSet? _layouts;
    StashReader? _reader;
    int _busy;

    /// <summary>
    /// True while a press is being read: from the screen copy until its read is queued (or turned down).
    /// Check it before copying the screen: a press that can't be read shouldn't make a copy.
    /// </summary>
    public bool Busy => Volatile.Read(ref _busy) == 1;

    /// <summary>True once slot maps are loaded (fresh or cached): without them a press can't read a tab.</summary>
    public bool Ready => _layouts is not null;

    /// <param name="status">Shown in the tray menu. Called from the read, on the thread that started it (UI thread).</param>
    /// <param name="queued">A snapshot was queued: time to upload. Called from the read, on the thread that started it.</param>
    public TabReader(SnapshotQueue queue, IconCache icons, Action<string> log, Action<string> status, Action queued) =>
        (_queue, _icons, _log, _status, _queued) = (queue, icons, log, status, queued);

    public void UseLayouts(LayoutSet layouts)
    {
        _layouts = layouts;
        _reader = new StashReader(layouts, _icons, _counts);
    }

    /// <summary>Read the tab in <paramref name="screen"/>, the game window as the hotkey copied it.</summary>
    public async Task ReadAsync(Frame screen)
    {
        // This press's slot maps, even if newer ones arrive while it's read.
        if (_reader is not { } reader || _layouts is not { } layouts) { _status("Not ready yet: the tab layouts haven't loaded"); return; }
        if (Interlocked.Exchange(ref _busy, 1) == 1) return; // the previous press is still being read (callers check Busy first)
        try
        {
            // The pixel work runs off the UI thread, so the tray stays responsive. It reads only the copy this
            // press made. Naming, queueing and the status come back to the caller's thread (the UI thread):
            // TabNamer isn't thread-safe, and SnapshotQueue relies on Enqueue and SyncAsync sharing one thread.
            var (frame, open, read, uncovered) = await Task.Run(() =>
            {
                var frame = screen.NormalisedTo1440();
                // The stash-open check looks at the same copy: its underline row sits at 1440p row
                // UnderlineRow, and this frame starts at row 0.
                if (!TabStrip.StashOpen(frame, top: 0)) return (frame, false, (TabRead?)null, false);
                var read = reader.Read(frame);
                return (frame, true, read, read is not null && TabStrip.StripUncovered(frame));
            });
            if (!open) { _status("The stash isn't open"); return; }
            if (read is null) { _status("No special tab recognised on screen"); return; }
            var label = layouts.Layouts[read.Tab.Layout].Label;
            var name = _namer.Choose(read.Tab.Layout, label, uncovered, uncovered ? await TabNameReader.ReadAsync(frame) : null);
            if (name is null) { _status("A tooltip covers the tab name: move the mouse off the tab buttons and press again"); return; }

            var snap = Snapshot.From(read, name, App.ToolVersion, layouts.Patch, DateTimeOffset.UtcNow);
            _queue.Enqueue(snap);
            var summary = $"{label} \"{name}\": {snap.Reads.Length} stacks";
            _log($"read {summary} (score {read.Tab.Score:F2})");
            _status($"{DateTime.Now:HH:mm} {summary}");
            _queued();
        }
        catch (Exception e) { _log($"read failed: {e}"); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }
}
