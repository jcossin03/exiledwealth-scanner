using EwCapture.Core;

namespace EwCapture.Tests;

public class ReadNotesTests
{
    static readonly DateTime T0 = new(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
    static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void APressSaysReadingUntilItFinishesThenGoesAway()
    {
        var notes = new ReadNotes();
        var id = notes.Start();
        Assert.Equal(NoteKind.Reading, Assert.Single(notes.At(At(60))).Kind); // a slow read never loses its note
        notes.Finish(id, true, "Currency: 42 stacks", At(60));
        var done = Assert.Single(notes.At(At(63)));
        Assert.Equal((NoteKind.Done, "Currency: 42 stacks"), (done.Kind, done.Text));
        Assert.Empty(notes.At(At(64)));
    }

    [Fact]
    public void PressesInARowStackInTheOrderTheyWereMade()
    {
        var notes = new ReadNotes();
        int a = notes.Start(), b = notes.Start();
        notes.Finish(a, true, "Currency: 42 stacks", At(0));
        Assert.Equal([NoteKind.Done, NoteKind.Reading], notes.At(At(0)).Select(n => n.Kind));
        notes.Finish(b, false, "The stash isn't open", At(1));
        Assert.Equal([a, b], notes.At(At(1)).Select(n => n.Id));
    }

    [Fact]
    public void TheSameProblemAgainKeepsOneLine()
    {
        var notes = new ReadNotes();
        notes.Problem("Not linked", At(0));
        notes.Problem("Not linked", At(5));
        Assert.Single(notes.At(At(11))); // its time starts over
    }

    [Fact]
    public void OldLinesGiveWayButAResultIsNeverLost()
    {
        var notes = new ReadNotes();
        var first = notes.Start();
        for (var i = 0; i < ReadNotes.MaxLines; i++) notes.Start();
        Assert.Equal(ReadNotes.MaxLines, notes.At(At(0)).Count);
        Assert.DoesNotContain(notes.At(At(0)), n => n.Id == first);
        notes.Finish(first, true, "Essences: 9 stacks", At(1));
        Assert.Contains(notes.At(At(1)), n => n.Text == "Essences: 9 stacks");
    }
}
