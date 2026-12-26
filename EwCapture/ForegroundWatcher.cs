namespace EwCapture;

/// <summary>
/// Says when another window comes to the front. Windows reports which window, nothing about what's in it,
/// and no read ever follows from it: the app only uses it to hold or release the read key.
/// </summary>
sealed class ForegroundWatcher : IDisposable
{
    // Windows keeps only a raw pointer to the callback: this field keeps it from being collected.
    readonly Native.WinEventProc _proc;
    readonly IntPtr _hook;

    /// <param name="changed">Called on the thread that made the watcher, which must run a message loop.</param>
    public ForegroundWatcher(Action changed)
    {
        _proc = (_, _, _, _, _, _, _) => changed();
        _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    /// <summary>False when Windows refused the hook.</summary>
    public bool Working => _hook != IntPtr.Zero;

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
        GC.KeepAlive(_proc);
    }
}
