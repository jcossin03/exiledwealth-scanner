using EwCapture.Core;

namespace EwCapture.Tests;

public class PressQueueTests
{
    readonly List<int> _started = [];
    readonly Dictionary<int, TaskCompletionSource> _reads = new();

    Task Read(int press)
    {
        _started.Add(press);
        return (_reads[press] = new TaskCompletionSource()).Task;
    }

    [Fact]
    public void PressesDuringAReadWaitAndAreReadInOrder()
    {
        var q = new PressQueue<int>(5, Read);
        Assert.False(q.Busy);
        Assert.True(q.Add(1));
        Assert.True(q.Add(2));
        Assert.True(q.Add(3));
        Assert.Equal([1], _started); // one at a time
        _reads[1].SetResult();
        Assert.Equal([1, 2], _started);
        Assert.True(q.Busy);
        _reads[2].SetResult();
        _reads[3].SetResult();
        Assert.Equal([1, 2, 3], _started);
        Assert.False(q.Busy);
    }

    [Fact]
    public void RefusesAPressOnceEnoughAreWaiting()
    {
        var q = new PressQueue<int>(2, Read);
        q.Add(1); // being read, not waiting
        q.Add(2);
        Assert.False(q.Full);
        q.Add(3);
        Assert.True(q.Full);
        Assert.False(q.Add(4));
        _reads[1].SetResult();
        Assert.False(q.Full);
        _reads[2].SetResult();
        _reads[3].SetResult();
        Assert.Equal([1, 2, 3], _started);
    }

    [Fact]
    public void ReadsAgainAfterGoingQuiet()
    {
        var q = new PressQueue<int>(2, Read);
        q.Add(1);
        _reads[1].SetResult();
        q.Add(2);
        Assert.Equal([1, 2], _started);
    }
}
