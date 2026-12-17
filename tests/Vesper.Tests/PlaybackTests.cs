using System.Net;
using System.Net.Http.Headers;
using Vesper.Core;
using Vesper.Player;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Vesper.Tests;

public sealed class PlaybackTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Vesper-Tests-");
    private readonly FakeTv tv = new();
    private readonly IProgress<string> progress = new Progress<string>();

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("8.8.8.8")]
    [InlineData("10.2")]
    [InlineData("172.32.0.1")]
    [InlineData("192.168.01.4")]
    [InlineData("10.0.1.1:8009")]
    [InlineData("239.2.3.4")]
    public void RejectsNonLanOrAmbiguousAddresses(string input) =>
        Assert.False(Network.TryParseLocal(input, out _));

    [Theory]
    [InlineData("10.10.32.1")]
    [InlineData("192.168.1.14")]
    [InlineData("172.26.7.44")]
    public void AcceptsLocalAddresses(string input) =>
        Assert.True(Network.TryParseLocal(input, out _));

    [Theory]
    [InlineData("file:///C:/Passwords.mp4")]
    [InlineData("javascript:alert()")]
    [InlineData("https://user:password@video.test/")]
    [InlineData("--exec some.exe")]
    public void BlocksNonWebLinks(string text) => Assert.Throws<ArgumentException>(() => Video.FromLink(text));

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
    public void PageLinksGetExtracted() => Assert.True(Video.FromLink("https://example.net/watch?v=42").IsPage);

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=xOvu3VaAXPA&list=sample", true)]
    [InlineData("https://YOUTU.BE/xOvu3VaAXPA", true)]
    [InlineData("https://youtube.com/watch?v=xOvu3VaAXPA", true)]
    [InlineData("https://m.youtube.com/watch?v=xOvu3VaAXPA", true)]
    [InlineData("https://www.youtube-nocookie.com/embed/xOvu3VaAXPA", true)]
    [InlineData("https://notyoutube.com/watch?v=xOvu3VaAXPA", false)]
    [InlineData("https://youtube.com.example.org/watch?v=xOvu3VaAXPA", false)]
    public void YouTubeRequestsTheBestPairWithoutForcingAnMp4OrAResolutionLimit(string url, bool youtube)
    {
        var page = Video.FromLink(url);
        Assert.Equal(youtube, page.IsYouTubePage);
        var args = MediaTools.DownloadArguments(page, folder.FullName);
        Assert.Contains("--no-playlist", args);
        Assert.Equal("--", args[^2]);
        Assert.Equal(page.Link!.AbsoluteUri, args[^1]);
        string format = args[Array.IndexOf(args, "-f") + 1];
        if (youtube)
        {
            Assert.Equal("bv*+ba/b", format);
            Assert.DoesNotContain("--merge-output-format", args);
            Assert.DoesNotContain("--recode-video", args);
        }
        else Assert.Contains("vcodec^=avc", format);
    }

    [Fact]
    public void DirectVideoIsNeverSentToThePageDownloader()
    {
        var item = Video.FromLink("https://www.youtube.com/video.webm");
        Assert.False(item.IsYouTubePage);
        Assert.Throws<ArgumentException>(() => MediaTools.DownloadArguments(item, folder.FullName));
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

    [Fact]
    public void RecoveredPacketsOnASmoothLinkDoNotTriggerAQualityWarning()
    {
        Assert.False(PlaybackController.HasSignificantLoss(null));
        Assert.False(PlaybackController.HasSignificantLoss(new(151606355, 5792, 298300, 640, 5)));
        Assert.True(PlaybackController.HasSignificantLoss(new(144733913, 7712847, 17546, 2619136, 154)));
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

    [MediaToolFact]
    public async Task LocalToolsProvidePreviewAndPlayableCompatibilityCopy()
    {
        string file = Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")!;
        var info = await MediaTools.ProbeAsync(file, default);
        Assert.NotNull(info);
        Assert.Equal(new FileInfo(file).Length, info.Size);
        Assert.True(info.Duration > TimeSpan.Zero);
        var preview = await MediaTools.PreviewAsync(file, info.Duration, default);
        Assert.True(preview is [0xff, 0xd8, .., 0xff, 0xd9]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var player = await Playback.StartAsync(tv, tv.Device, Video.Open(file), PlaybackMode.Compatible, progress, timeout.Token);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var bytes = await http.GetByteArrayAsync(player.Source.Url);
        var copy = Path.Combine(folder.FullName, "copy.mp4");
        await File.WriteAllBytesAsync(copy, bytes);
        var converted = await MediaTools.ProbeAsync(copy, default);
        Assert.Equal("h264", converted?.Codec);
        Assert.InRange(converted!.Height, 2, 1080);
        await using var smaller = await Playback.StartAsync(tv, tv.Device, Video.Open(file), PlaybackMode.Compact, progress, timeout.Token);
        Assert.False(smaller.Source.IsProgressive);
        Assert.Equal("video/mp4", smaller.Source.ContentType);
        Assert.True(smaller.Source.Length > 0);
        var smallCopy = Path.Combine(folder.FullName, "small.mp4");
        await File.WriteAllBytesAsync(smallCopy, await http.GetByteArrayAsync(smaller.Source.Url));
        var low = await MediaTools.ProbeAsync(smallCopy, default);
        Assert.Equal("h264", low?.Codec);
        Assert.InRange(low!.Height, 2, 480);
    }

    [MediaToolFact]
    public async Task ContinuousTsAndCastPlaylistBothProduceCompleteDecodableVideo()
    {
        string file = Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")!;
        var original = await MediaTools.ProbeAsync(file, default);
        Assert.NotNull(original?.Duration);
        tv.TransportType = "video/mp2ts";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        foreach (var kind in new[] { ReceiverKind.Dlna, ReceiverKind.Cast })
        {
            await using var player = await Playback.StartAsync(tv, tv.Device with { Kind = kind },
                Video.Open(file), PlaybackMode.LowBandwidth, progress, timeout.Token, original.Duration);
            Assert.True(player.Source.IsProgressive);
            Assert.Null(player.Source.Length);
            Assert.Equal(original.Duration, player.Source.Duration);
            Assert.Equal(Path.GetFileName(file), player.Source.Title);
            var url = player.Source.Url;
            string copy = Path.Combine(folder.FullName, kind + ".ts");
            await using (var output = File.Create(copy))
            {
                if (kind == ReceiverKind.Dlna)
                {
                    Assert.Equal("video/mp2ts", player.Source.ContentType);
                    using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    Assert.Equal(player.Source.ContentType, response.Content.Headers.ContentType?.MediaType);
                    await response.Content.CopyToAsync(output, timeout.Token);
                }
                else
                {
                    Assert.Equal("application/vnd.apple.mpegurl", player.Source.ContentType);
                    int next = 0;
                    while (true)
                    {
                        var playlist = await http.GetStringAsync(url, timeout.Token);
                        Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT", playlist);
                        var parts = playlist.Split('\n', StringSplitOptions.TrimEntries)
                            .Where(line => line.EndsWith(".ts", StringComparison.Ordinal)).ToArray();
                        Assert.NotEmpty(parts);
                        for (; next < parts.Length; next++)
                        {
                            Assert.Equal($"part{next:D8}.ts", parts[next]);
                            using var part = await http.GetAsync(new Uri(url, parts[next]), timeout.Token);
                            Assert.Equal("video/mp2t", part.Content.Headers.ContentType?.MediaType);
                            await part.Content.CopyToAsync(output, timeout.Token);
                        }
                        if (playlist.Contains("#EXT-X-ENDLIST")) break;
                        await Task.Delay(50, timeout.Token);
                    }
                }
            }
            var converted = await MediaTools.ProbeAsync(copy, timeout.Token);
            Assert.Equal("h264", converted?.Codec);
            Assert.InRange(converted!.Height, 2, 480);
            Assert.True((converted.Duration - original.Duration)?.Duration() < TimeSpan.FromSeconds(0.3));
            Assert.Equal(new FileInfo(copy).Length, player.BytesSent);
            Assert.True(player.PreparedThrough > TimeSpan.Zero);
            Assert.Equal(1, tv.TransportQueries);
        }
    }

    [MediaToolFact]
    public async Task UnreadableInputFailsBeforeTheReceiverIsContacted()
    {
        string file = Path.Combine(folder.FullName, "broken.mkv");
        await File.WriteAllTextAsync(file, "Invalid media");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Assert.ThrowsAsync<IOException>(() => Playback.StartAsync(tv, tv.Device, Video.Open(file),
            PlaybackMode.LowBandwidth, progress, timeout.Token));
        Assert.Null(tv.Source);
        File.Delete(file);
    }

    [MediaToolFact]
    public async Task ExtractsVideoFromLocalPageWithoutBrowser()
    {
        string file = Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")!;
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseSockets().UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var site = builder.Build();
        site.Run(async ctx =>
        {
            if (ctx.Request.Path == "/clip.mp4")
            {
                ctx.Response.ContentType = "video/mp4";
                ctx.Response.ContentLength = new FileInfo(file).Length;
                await ctx.Response.SendFileAsync(file);
            }
            else
            {
                ctx.Response.ContentType = "text/html";
                await ctx.Response.WriteAsync("<html><title>Fixture</title><body><video src='/clip.mp4' controls></video></body></html>");
            }
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await site.StartAsync(timeout.Token);
        var item = Video.FromLink(site.Urls.Single() + "/watch");
        await using var player = await StartAsync(item, timeout.Token);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        Assert.Equal(await File.ReadAllBytesAsync(file), await http.GetByteArrayAsync(player.Source.Url));
    }

    private sealed class MediaToolFactAttribute : FactAttribute
    {
        public MediaToolFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")))
                Skip = "Requires ffmpeg, ffprobe, yt-dlp and VESPER_TEST_CLIP pointing to a short MP4.";
        }
    }

    private Task<Playback> StartAsync(Video item, CancellationToken ct = default) =>
        Playback.StartAsync(tv, tv.Device, item, PlaybackMode.Direct, progress, ct);

    public void Dispose() => folder.Delete(true);

    private sealed class FakeTv : IReceiverProvider, IPlaybackSession, ITransportStreamProvider
    {
        public ReceiverKind Kind => ReceiverKind.Dlna;
        public Receiver Device { get; } = new("Test", IPAddress.Loopback, ReceiverKind.Dlna, new Uri("http://127.0.0.1/"));
        public MediaSource? Source { get; private set; }
        public bool Disposed { get; private set; }
        public bool Fail { get; set; }
        public bool FailSeek { get; set; }
        public bool FailCleanup { get; set; }
        public bool ReadMedia { get; set; }
        public Action? OnAccepted { get; set; }
        public bool FailNextStatus { get; set; }
        public string TransportType { get; set; } = "video/mp2t";
        public int TransportQueries { get; private set; }
        public Task<string> GetTransportStreamTypeAsync(Receiver receiver, CancellationToken ct)
        {
            TransportQueries++;
            return Task.FromResult(TransportType);
        }
        public Queue<PlaybackStatus> Reports { get; set; } = new();
        public List<TimeSpan> Seeks { get; } = [];
        public async Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct)
        {
            if (Fail) throw new IOException("Device busy.");
            Source = source;
            if (ReadMedia)
            {
                using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
                await http.GetByteArrayAsync(source.Url, ct);
            }
            OnAccepted?.Invoke();
            return this;
        }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return FailCleanup ? ValueTask.FromException(new IOException("Connection lost.")) : ValueTask.CompletedTask;
        }
        public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) => throw new NotSupportedException();
        public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) => throw new NotSupportedException();
        public int PauseCount { get; private set; }
        public int StopCount { get; private set; }
        public Task PauseAsync(CancellationToken ct) { PauseCount++; return Task.CompletedTask; }
        public Task ResumeAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SeekAsync(TimeSpan position, CancellationToken ct)
        {
            Seeks.Add(position);
            if (FailSeek) throw new TimeoutException();
            return Task.CompletedTask;
        }
        public Task StopAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            StopCount++;
            return FailCleanup ? Task.FromException(new IOException("Stop failed.")) : Task.CompletedTask;
        }
        public Task<PlaybackStatus> GetStatusAsync(CancellationToken ct)
        {
            if (!FailNextStatus) return Task.FromResult(Reports.Dequeue());
            FailNextStatus = false;
            throw new HttpRequestException("Temporary network interruption.");
        }
    }
}
