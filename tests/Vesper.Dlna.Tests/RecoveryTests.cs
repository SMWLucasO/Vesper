using Vesper.Core;
using Xunit;

namespace Vesper.Dlna.Tests;

public sealed class RecoveryTests
{
    private const string Url = "http://127.0.0.1:8123/unique/video.mp4?token=1&mode=2";
    private static readonly MediaSource Source = new(new Uri(Url), "Test", "video/mp4", 100);
    private static Task<IPlaybackSession> StartAsync(FakeTv tv, CancellationToken ct = default)
        => new DlnaProvider().PlayAsync(tv.Receiver, Source, ct);

    [Theory]
    [InlineData("PLAYING", true, true, true)]
    [InlineData("PLAYING", false, true, false)]
    [InlineData("PLAYING", true, false, false)]
    [InlineData("PAUSED_PLAYBACK", true, true, false)]
    [InlineData("STOPPED", true, true, false)]
    public async Task ReopeningStreamNeedsOwnershipAndNoNewGet(string state, bool same, bool interrupted, bool expected)
    {
        await using var tv = new FakeTv { State = state, TrackUri = same ? Url : Url + "&changed=true" };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver,
            Source with { Length = null, IsProgressive = true }, default);
        var recovery = Assert.IsAssignableFrom<IPlaybackRecovery>(session);
        Assert.Equal(expected, await recovery.TryStopStreamAsync(TimeSpan.FromMilliseconds(550125),
            () => interrupted, default));
        Assert.Equal(expected ? 1 : 0, tv.Requests.Count(r => r.Name.LocalName == "Stop"));
        Assert.Single(tv.Requests, r => r.Name.LocalName == "Play");
    }

    [Theory]
    [InlineData("STOPPED", 1)]
    [InlineData("PLAYING", 0)]
    public async Task LostAssignmentReadsBackTheExactTrackBeforeContinuing(string state, int expectedPlays)
    {
        await using var tv = new FakeTv
        {
            State = state,
            TrackUri = Url,
            DropReply = action => action == "SetAVTransportURI"
        };
        await tv.StartAsync();
        await using var session = await StartAsync(tv);
        Assert.Single(tv.Requests, x => x.Name.LocalName == "SetAVTransportURI");
        Assert.Single(tv.Requests, x => x.Name.LocalName == "GetPositionInfo");
        Assert.Equal(expectedPlays, tv.Requests.Count(x => x.Name.LocalName == "Play"));
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
    }

    [Theory]
    [InlineData("http://127.0.0.1:8123/unique/video.mp4?token=2&mode=2")]
    [InlineData("http://127.0.0.1:8123/other/video.mp4?token=1&mode=2")]
    [InlineData("NOT_IMPLEMENTED")]
    [InlineData(null)]
    public async Task LostAssignmentNeverControlsAnUnverifiedTrack(string? uri)
    {
        await using var tv = new FakeTv
        {
            State = "STOPPED",
            TrackUri = uri,
            DropReply = action => action == "SetAVTransportURI"
        };
        await tv.StartAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => StartAsync(tv));
        Assert.Single(tv.Requests, x => x.Name.LocalName == "SetAVTransportURI");
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName is "Play" or "Stop");
    }

    [Fact]
    public async Task LostPlayAndLostFirstReadbackOnlyRetryReadOnlyActions()
    {
        int checks = 0;
        await using var tv = new FakeTv
        {
            TrackUri = Url,
            DropReply = action => action == "Play" || (action == "GetTransportInfo" && ++checks == 1)
        };
        await tv.StartAsync();
        await using var session = await StartAsync(tv);
        Assert.Equal(["SetAVTransportURI", "Play", "GetTransportInfo", "GetTransportInfo", "GetPositionInfo"],
            tv.Requests.Select(x => x.Name.LocalName));
        tv.TrackUri = "http://127.0.0.1:8123/someone-else.mp4";
        await session.StopAsync(default);
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
    }

    [Fact]
    public async Task CurrentUriFallbackStillProtectsAReplacementWhenTrackUriIsUnavailable()
    {
        await using var tv = new FakeTv
        {
            CurrentUri = Url,
            DropReply = action => action == "Play",
            ErrorCode = x => x.Name.LocalName == "GetPositionInfo" ? 401 : 0
        };
        await tv.StartAsync();
        await using var session = await StartAsync(tv);
        tv.CurrentUri = "http://127.0.0.1:8123/other.mp4";
        await session.StopAsync(default);
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
        Assert.Equal(PlaybackState.Ended, (await session.GetStatusAsync(default)).State);
    }

    [Fact]
    public async Task LostPlayWithStoppedTrackDoesNotRestartIt()
    {
        await using var tv = new FakeTv
        {
            State = "STOPPED",
            TrackUri = Url,
            DropReply = action => action == "Play"
        };
        await tv.StartAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => StartAsync(tv));
        Assert.Single(tv.Requests, x => x.Name.LocalName == "Play");
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
    }

    [Fact]
    public async Task ExplicitTransitionRejectionAllowsOneRetryOnOurStoppedTrack()
    {
        int plays = 0;
        await using var tv = new FakeTv
        {
            State = "STOPPED",
            TrackUri = Url,
            ErrorCode = x => x.Name.LocalName switch
            {
                "SetAVTransportURI" => 701,
                "Play" when ++plays == 1 => 701,
                _ => 0
            }
        };
        await tv.StartAsync();
        await using var session = await StartAsync(tv);
        Assert.Equal(2, plays);
        Assert.Single(tv.Requests, x => x.Name.LocalName == "SetAVTransportURI");
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
    }

    [Fact]
    public async Task TransitionRejectionForAnotherTrackNeverStopsOrReplacesIt()
    {
        await using var tv = new FakeTv
        {
            TrackUri = "http://127.0.0.1:8123/other.mp4",
            ErrorCode = x => x.Name.LocalName == "SetAVTransportURI" ? 701 : 0
        };
        await tv.StartAsync();
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => StartAsync(tv));
        Assert.Equal(["SetAVTransportURI", "GetTransportInfo", "GetPositionInfo"], tv.Requests.Select(x => x.Name.LocalName));
    }

    [Fact]
    public async Task CallerCancellationNeverTriggersReadback()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tv = new FakeTv { StallReply = _ => received.TrySetResult() };
        await tv.StartAsync();
        var start = StartAsync(tv, limit.Token);
        await received.Task.WaitAsync(limit.Token);
        limit.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Single(tv.Requests);
    }

    [Fact]
    public async Task HttpClientTimeoutTriggersReadbackWithinStartupBudget()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await using var tv = new FakeTv
        {
            TrackUri = Url,
            State = "STOPPED",
            StallReply = action => action == "SetAVTransportURI"
        };
        await tv.StartAsync();
        await using var session = await StartAsync(tv, limit.Token);
        Assert.Equal(["SetAVTransportURI", "GetTransportInfo", "GetPositionInfo", "Play"],
            tv.Requests.Select(x => x.Name.LocalName));
    }
}
