using System.Net.Http.Headers;
using Vesper.Core;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class PlaybackTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Vesper-Tests-");
    private readonly FakeTv tv = new();
    private readonly IProgress<string> progress = new Progress<string>();

    [Fact]
    public async Task OriginalBytesReachReceiverAndServerClosesOnDispose()
    {
        var path = Path.Combine(folder.FullName, "a & b.MKV");
        byte[] expected = new byte[500000];
        Random.Shared.NextBytes(expected);
        await File.WriteAllBytesAsync(path, expected);
        var item = Video.Open(path);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var player = await StartAsync(item);
        await using (player)
        {
            Assert.True(player.WaitingForRequest);
            Assert.Equal("video/x-matroska", player.Source.ContentType);
            Assert.Equal("a & b.MKV", player.Source.Title);
            Assert.Equal(expected.Length, player.Source.Length);
            http.DefaultRequestHeaders.Range = new RangeHeaderValue(200123, 494321);
            Assert.Equal(expected[200123..494322], await http.GetByteArrayAsync(tv.Source!.Url));
            Assert.False(player.WaitingForRequest);
            Assert.Equal(294199, player.BytesSent);
        }
        Assert.True(tv.Disposed);
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync(tv.Source!.Url));
        File.Delete(path);
    }

    [Fact]
    public async Task ScreenSharingRejectsSavedPositionsAndFileConversionsBeforeContactingTv()
    {
        var video = Video.FromCapture(new(CaptureKind.Window, 1, 2, "Window", false));
        await Assert.ThrowsAsync<ArgumentException>(() => Playback.StartAsync(tv, tv.Device, video,
            PlaybackMode.Direct, progress, default, startPosition: TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAsync<ArgumentException>(() => Playback.StartAsync(tv, tv.Device, video,
            PlaybackMode.Compatible, progress, default));
        Assert.Null(tv.Source);
    }

    [Fact]
    public async Task ClosedWindowCannotFallBackToCapturingDesktop()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;
        var video = Video.FromCapture(new(CaptureKind.Window, -1, 2, "Window", false));
        await Assert.ThrowsAsync<IOException>(() => StartAsync(video));
        Assert.Null(tv.Source);
    }

    [Fact]
    public async Task DirectLinkPreservesQueryAndDoesNotStartLocalServer()
    {
        const string url = "https://example.net/watch.MP4?secret=123&token=456";
        await using var player = await StartAsync(Video.FromLink(url));
        Assert.Equal(url, tv.Source!.Url.AbsoluteUri);
        Assert.Equal("watch.MP4", tv.Source.Title);
        Assert.Equal("video/mp4", tv.Source.ContentType);
        Assert.Null(player.BytesSent);
    }

    [Theory]
    [InlineData(".ts", "video/mp2ts", "video/mp2ts", 1)]
    [InlineData(".ts", "arbitrary", "video/mp2t", 1)]
    [InlineData(".mp4", "video/mp2ts", "video/mp4", 0)]
    public async Task LocalTransportMatchesMetadataAndResponse(string extension, string advertised, string expected, int probes)
    {
        string path = Path.Combine(folder.FullName, "movie" + extension);
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        tv.TransportType = advertised;
        await using var player = await StartAsync(Video.Open(path));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var get = await http.GetAsync(tv.Source!.Url);
        Assert.Equal(expected, tv.Source.ContentType);
        Assert.Equal(expected, get.Content.Headers.ContentType?.MediaType);
        Assert.Equal(probes, tv.TransportQueries);
        Assert.Equal(new byte[] { 1, 2, 3 }, await get.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task FailedPlayReleasesVideoAndReportsNoRequest()
    {
        var file = Path.Combine(folder.FullName, "clip.mp4");
        File.WriteAllBytes(file, [1]);
        tv.Fail = true;
        var error = await Assert.ThrowsAsync<IOException>(() => StartAsync(Video.Open(file)));
        Assert.Contains("No video request", error.Message);
        File.Delete(file);
    }

    [Fact]
    public async Task CancelledPlayDoesNotContactDevice()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StartAsync(Video.FromLink("https://example.net/test.mp4"), cancel.Token));
        Assert.Null(tv.Source);
    }

    [Fact]
    public async Task CancellationDuringServerStartupDoesNotStartReceiver()
    {
        string path = Path.Combine(folder.FullName, "clip.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var player = await Playback.StartAsync(tv, tv.Device, Video.Open(path),
                PlaybackMode.Direct, progress, cancel.Token, serverStarted: (_, _) => cancel.Cancel());
        });
        Assert.Null(tv.Source);
        Assert.Equal(0, tv.StopCount);
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task CancellationAsReceiverAcceptsPlayStopsAndReleasesItBeforeResume()
    {
        string path = Path.Combine(folder.FullName, "clip.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        using var cancel = new CancellationTokenSource();
        tv.ReadMedia = true;
        tv.Reports.Enqueue(new(PlaybackState.Playing, TimeSpan.FromSeconds(1)));
        tv.OnAccepted = cancel.Cancel;
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await using var player = await Playback.StartAsync(tv, tv.Device, Video.Open(path),
                PlaybackMode.Direct, progress, cancel.Token, TimeSpan.FromHours(2), TimeSpan.FromHours(1));
        });
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.Empty(tv.Seeks);
        Assert.Equal(1, tv.StopCount);
        Assert.True(tv.Disposed);
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData(ReceiverKind.Cast, "https://youtu.be/xOvu3VaAXPA")]
    [InlineData(ReceiverKind.Dlna, "https://example.net/movie.mp4")]
    [InlineData(ReceiverKind.Dlna, "https://example.net/watch?id=123")]
    public async Task AdaptiveRejectsIncompatibleReceiversOrUrlsBeforeAnyDownload(ReceiverKind kind, string link)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Playback.StartAsync(tv, tv.Device with { Kind = kind },
            Video.FromLink(link), PlaybackMode.Adaptive4K, progress, default));
        Assert.Null(tv.Source);
    }

    [Fact]
    public async Task ControllerStopsExactlyOnceAfterCancellation()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controller = new PlaybackController { Updated = _ => ready.TrySetResult() };
        var run = controller.RunAsync(tv, tv.Device, Video.FromLink("https://example.net/movie.mp4"), PlaybackMode.Direct, progress, cts.Token);
        await ready.Task.WaitAsync(cts.Token);
        await controller.ControlAsync((session, token) => session.PauseAsync(token), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, tv.PauseCount);
        Assert.Equal(1, tv.StopCount);
        Assert.True(tv.Disposed);
    }

    [Theory]
    [InlineData(3605, false)]
    [InlineData(5399, true)]
    public async Task DlnaTransientStopDuringSeekDoesNotEndALongMovie(int finalSeconds, bool completed)
    {
        var duration = TimeSpan.FromMinutes(90);
        var positions = new List<TimeSpan>();
        tv.Reports = new([
            new(PlaybackState.Playing, TimeSpan.FromHours(1)),
            new(PlaybackState.Stopped),
            new(PlaybackState.Playing, TimeSpan.FromSeconds(finalSeconds)),
            new(PlaybackState.Stopped),
            new(PlaybackState.Stopped)
        ]);
        var controller = new PlaybackController
        {
            Updated = update =>
            {
                if (update.Status.Position is { } time) positions.Add(time);
            }
        };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string path = Path.Combine(folder.FullName, "movie.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        tv.ReadMedia = true;
        await controller.RunAsync(tv, tv.Device, Video.Open(path), PlaybackMode.Direct, progress, limit.Token, duration);
        Assert.Equal(new[] { TimeSpan.FromHours(1), TimeSpan.FromSeconds(finalSeconds) }, positions);
        Assert.Equal(completed, controller.Completed);
        Assert.True(tv.Disposed);
        Assert.Empty(tv.Reports);
    }

    [Fact]
    public async Task ResumeWaitsForPlaybackRetriesOnlyStatusAndSeeksOnce()
    {
        var bookmark = TimeSpan.FromSeconds(3723);
        var duration = TimeSpan.FromMinutes(90);
        string path = Path.Combine(folder.FullName, "long.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        tv.ReadMedia = true;
        tv.FailNextStatus = true;
        tv.Reports = new([new(PlaybackState.Playing, TimeSpan.Zero, duration), new(PlaybackState.Playing, TimeSpan.FromSeconds(1))]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var player = await Playback.StartAsync(tv, tv.Device, Video.Open(path), PlaybackMode.Direct,
            progress, timeout.Token, duration, bookmark);
        Assert.Empty(tv.Reports);
        Assert.Equal(bookmark, Assert.Single(tv.Seeks));
        Assert.Equal(0, tv.StopCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedResumeReleasesSessionAndDoesNotReplaySeek(bool failCleanup)
    {
        string path = Path.Combine(folder.FullName, "long.mp4");
        await File.WriteAllBytesAsync(path, [1]);
        tv.ReadMedia = tv.FailSeek = true;
        tv.FailCleanup = failCleanup;
        tv.Reports = new([new(PlaybackState.Playing, TimeSpan.FromSeconds(1))]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<IOException>(() => Playback.StartAsync(tv, tv.Device,
            Video.Open(path), PlaybackMode.Direct, progress, timeout.Token, TimeSpan.FromHours(2), TimeSpan.FromHours(1)));
        Assert.Contains("Weak Wi-Fi", error.Message);
        Assert.IsType<TimeoutException>(error.InnerException);
        Assert.Single(tv.Seeks);
        Assert.Equal(1, tv.StopCount);
        Assert.True(tv.Disposed);
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    private Task<Playback> StartAsync(Video item, CancellationToken ct = default) =>
        Playback.StartAsync(tv, tv.Device, item, PlaybackMode.Direct, progress, ct);

    public void Dispose() => folder.Delete(true);
}
