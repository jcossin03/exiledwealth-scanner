using EwCapture.Core;

namespace EwCapture;

/// <summary>
/// The in-game notes: a few lines just right of the stash panel that say what each press read. It only
/// shows text. It never takes focus, clicks go through it to the game, and Windows leaves it out of
/// screen copies, so a note can't cover a tab that's being read.
/// </summary>
sealed class ReadNotesWindow : Form
{
    static readonly Color Back = Color.FromArgb(20, 17, 14), Edge = Color.FromArgb(92, 74, 48), Words = Color.FromArgb(232, 222, 204);

    readonly ReadNotes _notes;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 250 };
    IReadOnlyList<ReadNote> _shown = [];
    Font _font = new("Segoe UI", 18, GraphicsUnit.Pixel);
    GameWindow.Window? _game;
    bool _leftOutOfCopies;

    public ReadNotesWindow(ReadNotes notes)
    {
        _notes = notes;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None; // sized from the game window, not the monitor's scaling
        BackColor = Back;
        DoubleBuffered = true;
        Opacity = 0.93;
        Text = "Exiled Wealth";
        _tick.Tick += (_, _) => Draw();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _leftOutOfCopies = Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
    }

    /// <summary>Show the notes as they are now, over <paramref name="game"/>. They go away by themselves.</summary>
    public void ShowOver(GameWindow.Window game)
    {
        if (game.Height != _game?.Height)
        {
            var old = _font;
            _font = new Font("Segoe UI", Math.Max(13f, (float)(20 * game.Scale)), GraphicsUnit.Pixel);
            old.Dispose();
        }
        _game = game;
        Draw();
    }

    /// <summary>The notes changed: redraw them, if there's a game window to draw them over.</summary>
    public void Draw()
    {
        _shown = _notes.At(DateTime.UtcNow);
        if (_game is not { } game || _shown.Count == 0)
        {
            _tick.Stop();
            Hide();
            return;
        }
        _ = Handle; // made by now, so _leftOutOfCopies is known
        int widest = (int)(800 * game.Scale);
        var width = Math.Min(widest, _shown.Max(n => TextRenderer.MeasureText(Line(n), _font).Width) + 2 * Pad);
        // Right of the part a read copies. A narrow window has no room there: keep the notes inside it.
        int clear = game.Origin.X + GameWindow.PanelWidth(game), room = game.Origin.X + game.Width - width;
        if (room < clear && !_leftOutOfCopies) { Hide(); return; } // would end up in the next copy
        SetBounds(Math.Min(clear + Pad, room), game.Origin.Y + (int)(110 * game.Scale), width, _shown.Count * RowHeight + Pad);
        if (!Visible) Show();
        // The game can put itself above other topmost windows: come back on top, still without focus.
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
        Invalidate();
        _tick.Start();
    }

    int Pad => Math.Max(6, _font.Height / 2);
    int RowHeight => (int)(_font.Height * 1.35);

    static string Line(ReadNote n) => n.Kind switch { NoteKind.Done => "✓  ", NoteKind.Problem => "!  ", _ => "" } + n.Text;

    protected override void OnPaint(PaintEventArgs e)
    {
        using (var pen = new Pen(Edge)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        var y = Pad / 2;
        foreach (var n in _shown)
        {
            var color = n.Kind switch { NoteKind.Done => Color.FromArgb(150, 214, 140), NoteKind.Problem => Color.FromArgb(240, 180, 90), _ => Words };
            TextRenderer.DrawText(e.Graphics, Line(n), _font, new Rectangle(Pad, y, Width - 2 * Pad, RowHeight), color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            y += RowHeight;
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _tick.Dispose(); _font.Dispose(); }
    }
}
