namespace EwCapture;

/// <summary>
/// A message-only window that owns one global hotkey. RegisterHotKey, not a
/// low-level keyboard hook: Windows hands us this one combination and nothing else.
/// Windows takes a registered key away from every program, so the app holds it only while the
/// game is in front: otherwise Shift+3 as the read key would mean no "#" anywhere on the PC.
/// </summary>
sealed class HotkeyWindow : NativeWindow, IDisposable
{
    const int Id = 1;
    readonly uint _modifiers;
    readonly Keys _key;
    readonly Action _onPressed;
    bool _held, _disposed;

    /// <summary>Whether Windows gave us the key the last time we asked: false means another program has it.</summary>
    public bool Registered { get; private set; }

    /// <summary>Takes the key at once, so the caller knows whether it can be had.</summary>
    public HotkeyWindow(uint modifiers, Keys key, Action onPressed)
    {
        (_modifiers, _key, _onPressed) = (modifiers, key, onPressed);
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
        Hold();
    }

    /// <summary>Take the key, if we don't have it.</summary>
    public void Hold()
    {
        if (_held || _disposed) return;
        Registered = _held = Native.RegisterHotKey(Handle, Id, _modifiers | Native.MOD_NOREPEAT, (uint)_key);
    }

    /// <summary>Give the key back to Windows until the next <see cref="Hold"/>.</summary>
    public void Release()
    {
        if (!_held) return;
        Native.UnregisterHotKey(Handle, Id);
        _held = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && m.WParam == Id) _onPressed();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Release();
        _disposed = true;
        DestroyHandle();
    }
}
