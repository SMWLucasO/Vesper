using Vesper.Core;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class PlaybackClockTests
{
    [Fact]
    public void RecoveredPacketsOnASmoothLinkDoNotTriggerAQualityWarning()
    {
        Assert.False(PlaybackController.HasSignificantLoss(null));
        Assert.False(PlaybackController.HasSignificantLoss(new(151606355, 5792, 298300, 640, 5)));
        Assert.True(PlaybackController.HasSignificantLoss(new(144733913, 7712847, 17546, 2619136, 154)));
    }

    [Fact]
    public void DoesNotMistakeAnIdleHisenseForProgress()
    {
        var accepted = new PlaybackStatus(PlaybackState.Playing, TimeSpan.Zero);
        Assert.True(new PlayerUpdate(accepted, 0, true).IsStarting);
        Assert.True(new PlayerUpdate(accepted, 1234, false).IsStarting);
        var playing = accepted with { Position = TimeSpan.FromSeconds(1) };
        Assert.False(new PlayerUpdate(playing, 1234, false).IsStarting);
        Assert.True(new PlayerUpdate(accepted with { Duration = TimeSpan.FromSeconds(14) }, 1234, false).IsStarting);
        Assert.False(new PlayerUpdate(accepted with { State = PlaybackState.Paused }, 1234, false).IsStarting);
    }

    [Fact]
    public void FrozenClockRequiresRepeatReportsAndResetsOnPauseOrProgress()
    {
        var clock = new PlaybackClock();
        var playing = new PlaybackStatus(PlaybackState.Playing, TimeSpan.FromSeconds(69));
        Assert.False(clock.Observe(playing, TimeSpan.Zero));
        Assert.False(clock.Observe(playing, TimeSpan.FromSeconds(6)));
        Assert.True(clock.Observe(playing, TimeSpan.FromSeconds(7)));
        Assert.False(clock.Observe(playing with { State = PlaybackState.Paused }, TimeSpan.FromSeconds(8)));
        Assert.False(clock.Observe(playing, TimeSpan.FromSeconds(90)));
        Assert.False(clock.Observe(playing, TimeSpan.FromSeconds(91)));
        Assert.False(clock.Observe(playing with { Position = TimeSpan.FromSeconds(70) }, TimeSpan.FromSeconds(93)));
        Assert.Equal(TimeSpan.Zero, clock.Stationary);
    }
}
