namespace EwCapture.Core;

public enum NoteKind { Reading, Done, Problem }

/// <param name="Until">When the note goes away; a press still being read stays until it finishes.</param>
public sealed record ReadNote(int Id, NoteKind Kind, string Text, DateTime Until);

/// <summary>
/// What the in-game notes say: one line per press, "Reading…" at first, then what was read or why it wasn't.
/// Presses in a row stack up, so a player going through their tabs sees each one land. This only decides
/// what to show; the window that draws it asks <see cref="At"/>. Used from one thread.
/// </summary>
public sealed class ReadNotes
{
    /// <summary>A problem stays longer: it takes longer to read than "Currency: 42 stacks".</summary>
    public static readonly TimeSpan ShowDone = TimeSpan.FromSeconds(4), ShowProblem = TimeSpan.FromSeconds(7);
    public const int MaxLines = 6;

    readonly List<ReadNote> _notes = [];
    int _lastId;

    /// <summary>A press was copied and will be read: returns the id to finish it with.</summary>
    public int Start()
    {
        Add(new ReadNote(++_lastId, NoteKind.Reading, "Reading…", DateTime.MaxValue));
        return _lastId;
    }

    /// <summary>A press is done. Its note changes in place, or comes back if newer ones pushed it out.</summary>
    public void Finish(int id, bool ok, string text, DateTime now)
    {
        var note = new ReadNote(id, ok ? NoteKind.Done : NoteKind.Problem, text, now + (ok ? ShowDone : ShowProblem));
        var at = _notes.FindIndex(n => n.Id == id);
        if (at >= 0) _notes[at] = note; else Add(note);
    }

    /// <summary>A press that couldn't be read at all. The same problem again keeps its one line.</summary>
    public void Problem(string text, DateTime now)
    {
        _notes.RemoveAll(n => n.Kind == NoteKind.Problem && n.Text == text);
        Add(new ReadNote(++_lastId, NoteKind.Problem, text, now + ShowProblem));
    }

    /// <summary>The notes to show at <paramref name="now"/>, oldest first.</summary>
    public IReadOnlyList<ReadNote> At(DateTime now)
    {
        _notes.RemoveAll(n => n.Until <= now);
        return _notes.ToArray();
    }

    void Add(ReadNote note)
    {
        _notes.Add(note);
        if (_notes.Count > MaxLines) _notes.RemoveAt(0);
    }
}
