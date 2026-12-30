using EwCapture.Core;

namespace EwCapture.Tests;

public class UploadBatchTests
{
    static readonly DateTime T0 = new(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc);
    static DateTime At(double seconds) => T0.AddSeconds(seconds);
    static readonly DateTime NoWait = DateTime.MinValue;

    [Fact]
    public void ARetryTickDrainsWhenNoBatchIsCollecting()
    {
        var b = new UploadBatch();
        Assert.True(b.DrainNow(At(0), NoWait)); // reads left from a failed drain go on the next tick
    }

    [Fact]
    public void AReadWaitsFiveSecondsForTheNextPress()
    {
        var b = new UploadBatch();
        b.Add(At(0));
        Assert.False(b.DrainNow(At(0), NoWait));
        Assert.False(b.DrainNow(At(4), NoWait)); // a retry tick meanwhile leaves it alone
        Assert.True(b.DrainNow(At(5), NoWait));
    }

    [Fact]
    public void EachPressRestartsTheQuietSpell()
    {
        var b = new UploadBatch();
        b.Add(At(0));
        b.Add(At(3));
        Assert.False(b.DrainNow(At(6), NoWait)); // 6 s after the first press, but only 3 s after the last
        Assert.True(b.DrainNow(At(8), NoWait));
    }

    [Fact]
    public void GoingFromTabToTabStillSendsAboutEveryTenSeconds()
    {
        var b = new UploadBatch();
        for (var s = 0; s < 10; s += 2) b.Add(At(s));
        Assert.False(b.DrainNow(At(9), NoWait));
        b.Add(At(10));
        Assert.True(b.DrainNow(At(10), NoWait)); // the press that reaches ten seconds sends it
    }

    [Fact]
    public void AWaitTheServerAskedForHoldsEvenADueBatch()
    {
        var b = new UploadBatch();
        b.Add(At(0));
        var retryAfter = At(300);
        Assert.False(b.DrainNow(At(30), retryAfter));
        Assert.False(b.DrainNow(At(299), retryAfter));
        Assert.True(b.DrainNow(At(300), retryAfter));

        var idle = new UploadBatch();
        Assert.False(idle.DrainNow(At(60), retryAfter)); // a plain retry waits too
    }

    [Fact]
    public void ADrainTakesTheBatchAndAPressDuringItsRequestStartsANewOne()
    {
        var b = new UploadBatch();
        b.Add(At(0));
        b.Add(At(4));
        b.Taken();                               // the drain at 9 s sends both reads
        Assert.False(b.Collecting);
        b.Add(At(10));                           // pressed while that request was out
        Assert.True(b.Collecting);
        Assert.False(b.DrainNow(At(12), NoWait)); // a fresh 5 s, not the old batch's ten
        Assert.True(b.DrainNow(At(15), NoWait));
    }

    [Fact]
    public void AnOldBatchStartDoesNotSendTheNextPressAtOnce()
    {
        var b = new UploadBatch();
        b.Add(At(0));
        b.Taken();                                 // drained with nothing (or everything) waiting
        b.Add(At(600));
        Assert.False(b.DrainNow(At(600), NoWait)); // not "waited ten seconds already"
    }
}
