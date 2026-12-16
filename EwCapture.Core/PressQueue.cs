namespace EwCapture.Core;

/// <summary>
/// Presses of the read key, read one at a time in the order they came. A press made while an earlier one
/// is still being read waits its turn with the screen copy it already made, so it costs no second copy
/// (GGG: one screen read per manual key press) and the player can go from tab to tab without waiting.
/// At most <paramref name="maxWaiting"/> wait, since each holds a copy in memory: check <see cref="Full"/>
/// before making one. Used from one thread (the tray app's UI thread).
/// </summary>
/// <param name="read">Reads one press. It must not throw.</param>
public sealed class PressQueue<T>(int maxWaiting, Func<T, Task> read)
{
    readonly Queue<T> _waiting = new();

    /// <summary>True from the first press until the last one waiting has been read.</summary>
    public bool Busy { get; private set; }

    /// <summary>True when another press would be refused.</summary>
    public bool Full => _waiting.Count >= maxWaiting;

    /// <summary>Reads the press now, or after those before it. False when <see cref="Full"/>.</summary>
    public bool Add(T press)
    {
        if (Full) return false;
        _waiting.Enqueue(press);
        if (!Busy) _ = ReadAll();
        return true;
    }

    async Task ReadAll()
    {
        Busy = true;
        try { while (_waiting.TryDequeue(out var press)) await read(press); }
        finally { Busy = false; }
    }
}
