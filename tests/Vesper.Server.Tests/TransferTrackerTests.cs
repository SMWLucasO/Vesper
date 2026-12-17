namespace Vesper.Server.Tests;

public sealed class TransferTrackerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateDisconnectCannotChangeTheOutcomeOfANewerSeek(bool completed)
    {
        var tracker = new TransferTracker();
        using (var original = tracker.Begin(0, 1000, null, null, null, null))
        {
            using var seek = tracker.Begin(700, 300, null, 600, null, null);
            Assert.False(seek.Interrupted);
            if (completed) seek.Complete();
            // The first GET is abandoned after the newer range finishes.
        }

        var current = Assert.IsType<MediaTransfer>(tracker.Latest?.Snapshot());
        Assert.Equal(2, current.Id);
        Assert.Equal(700, current.Offset);
        Assert.Equal(300, current.Length);
        Assert.Equal(600, current.MaxRetrySeconds);
        Assert.Equal(!completed, current.Interrupted);
        Assert.Equal(completed ? 0 : current.Id, tracker.InterruptedTransfer);
    }

    [Fact]
    public void NextGetStartsCleanAfterInterruptedTransfer()
    {
        var tracker = new TransferTracker();
        tracker.Begin(0, null, null, null, null, null).Dispose();
        Assert.Equal(1, tracker.InterruptedTransfer);
        using var recovery = tracker.Begin(0, null, null, null, null, null);
        Assert.Equal(0, tracker.InterruptedTransfer);
        recovery.Complete();
    }
}
