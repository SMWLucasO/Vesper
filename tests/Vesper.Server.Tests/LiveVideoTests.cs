using System.Net;
using System.Text;

namespace Vesper.Server.Tests;

public sealed class LiveVideoTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Vesper-Live-");
    private readonly TaskCompletionSource producer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(6));
    private readonly HttpClient client = new(new SocketsHttpHandler { UseProxy = false, MaxResponseDrainSize = 0 });
    private CancellationToken Ct => deadline.Token;
    private SegmentedVideo Video => new(folder.FullName, producer.Task, live: true);

    private static void Publish(string path, byte[] bytes)
    {
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, true);
    }

    private string Playlist(params int[] indexes)
    {
        var text = $"#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:{indexes[0]}\n"
            + "#EXT-X-INDEPENDENT-SEGMENTS\n"
            + string.Concat(indexes.Select(i => $"#EXTINF:1.0,\npart{i:D8}.ts\n"));
        Publish(Video.PlaylistPath, Encoding.UTF8.GetBytes(text));
        return text;
    }

    [Fact]
    public async Task DlnaStartsWithOnePublishedPartAndIgnoresIncompleteOrUnrelatedFiles()
    {
        Publish(Video.SegmentPath(222) + ".tmp", [2]);
        Publish(Video.SegmentPath(223), []);
        Publish(Path.Combine(folder.FullName, "part1234567a.ts"), [3]);
        var ready = Video.WaitForBufferAsync(false, Ct);
        Assert.False(ready.IsCompleted);
        Publish(Video.SegmentPath(221), [1]);
        await ready;
        Assert.False(producer.Task.IsCompleted);
        producer.SetResult();
        await using var server = await MediaServer.StartProgressiveAsync(Video, false,
            IPAddress.Loopback, IPAddress.Loopback, Ct);
        Assert.Equal(new byte[] { 1 }, await client.GetByteArrayAsync(server.Url, Ct));
    }

    [Fact]
    public async Task DlnaReconnectsAtTheLatestPartAndSkipsAnExpiredWindow()
    {
        for (int i = 20; i < 28; i++) Publish(Video.SegmentPath(i), [(byte)i]);
        await using var server = await MediaServer.StartProgressiveAsync(Video, false,
            IPAddress.Loopback, IPAddress.Loopback, Ct);
        using (var probe = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            Assert.Null(probe.Content.Headers.ContentLength);
            Assert.Contains("none", probe.Headers.AcceptRanges);
            var first = new byte[1];
            await (await probe.Content.ReadAsStreamAsync(Ct)).ReadExactlyAsync(first, Ct);
            Assert.Equal(27, first[0]);
        }

        Publish(Video.SegmentPath(28), [28]);
        using var resumed = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, Ct);
        await using var stream = await resumed.Content.ReadAsStreamAsync(Ct);
        Assert.True(server.InspectTransfer() is { MaxRetrySeconds: null });
        var buffer = new byte[1];
        await stream.ReadExactlyAsync(buffer, Ct);
        Assert.Equal(28, buffer[0]);
        foreach (var file in folder.EnumerateFiles()) file.Delete();
        Publish(Video.SegmentPath(90), [90]);
        await stream.ReadExactlyAsync(buffer, Ct);
        Assert.Equal(90, buffer[0]);
        Publish(Video.SegmentPath(91), [91]);
        producer.SetResult();
        await stream.ReadExactlyAsync(buffer, Ct);
        Assert.Equal(91, buffer[0]);
        Assert.Equal(0, await stream.ReadAsync(buffer, Ct));
        Assert.Equal(0, server.InterruptedTransfer);
    }

    [Fact]
    public async Task OpenPartSurvivesExpiryAndNextReadCatchesUpAfterBackpressure()
    {
        var video = Video;
        Publish(video.SegmentPath(31), [31]);
        var first = await video.OpenNextAsync(0, 0, Ct);
        Assert.NotNull(first);
        using (var handle = first.Value.Handle)
        {
            File.Delete(video.SegmentPath(31));
            for (int i = 32; i <= 38; i++) Publish(video.SegmentPath(i), [(byte)i]);
            var buffer = new byte[1];
            Assert.Equal(1, await RandomAccess.ReadAsync(handle, buffer, 0, Ct));
            Assert.Equal(31, buffer[0]);
        }
        var next = await video.OpenNextAsync(32, 0, Ct);
        Assert.NotNull(next);
        using (next.Value.Handle) Assert.Equal(38, next.Value.Index);
    }

    [Fact]
    public async Task ATransientlyLockedPartCanBeSupersededByTheNextPublication()
    {
        var video = Video;
        Publish(video.SegmentPath(41), [41]);
        using var locked = File.Open(video.SegmentPath(41), FileMode.Open, FileAccess.Read, FileShare.None);
        var waiting = video.OpenNextAsync(41, 0, Ct);
        Assert.False(waiting.IsCompleted);
        Publish(video.SegmentPath(42), [42]);
        var next = await waiting;
        Assert.NotNull(next);
        using (next.Value.Handle) Assert.Equal(42, next.Value.Index);
    }

    [Fact]
    public async Task FinishedCaptureNeedsAPlayableWindowAtStartup()
    {
        producer.SetResult();
        await Assert.ThrowsAsync<IOException>(() => Video.WaitForBufferAsync(false, Ct));
        Publish(Video.SegmentPath(75), [75]);
        Publish(Video.SegmentPath(76), [76]);
        Playlist(75, 76);
        await Assert.ThrowsAsync<IOException>(() => Video.WaitForBufferAsync(true, Ct));
    }

    [Fact]
    public async Task CastWaitsForThreeConsecutiveAdvertisedPartsAndServesSlidingUpdates()
    {
        Publish(Video.SegmentPath(50), [50]);
        Publish(Video.SegmentPath(51), [51]);
        Playlist(50, 51);
        var ready = Video.WaitForBufferAsync(true, Ct);
        Assert.False(ready.IsCompleted);
        Publish(Video.SegmentPath(52), [52]);
        await Task.Delay(100, Ct);
        Assert.False(ready.IsCompleted);
        Playlist(50, 52, 52);
        await Task.Delay(100, Ct);
        Assert.False(ready.IsCompleted);
        var initial = Playlist(50, 51, 52);
        await ready;
        await using var server = await MediaServer.StartProgressiveAsync(Video, true,
            IPAddress.Loopback, IPAddress.Loopback, Ct);
        Assert.Equal(initial, await client.GetStringAsync(server.Url, Ct));
        Publish(Video.SegmentPath(53), [53]);
        var updated = Playlist(51, 52, 53);
        File.Delete(Video.SegmentPath(50));
        Assert.Equal(updated, await client.GetStringAsync(server.Url, Ct));
        Assert.Equal(0, server.BytesSent);
        using var expired = await client.GetAsync(new Uri(server.Url, "part00000050.ts"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        Assert.Equal(new byte[] { 53 }, await client.GetByteArrayAsync(new Uri(server.Url, "part00000053.ts"), Ct));
        Assert.Equal(1, server.BytesSent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CaptureErrorsAndCancellationEndBufferWaits(bool hls)
    {
        using var stop = new CancellationTokenSource();
        var pending = Video.WaitForBufferAsync(hls, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        var failed = Video.WaitForBufferAsync(hls, Ct);
        producer.SetException(new IOException("Capture stopped"));
        Assert.Equal("Capture stopped", (await Assert.ThrowsAsync<IOException>(() => failed)).Message);
    }

    [Fact]
    public async Task ServerStopInterruptsAGetWaitingForTheNextFrame()
    {
        Publish(Video.SegmentPath(991), [1]);
        await using var server = await MediaServer.StartProgressiveAsync(Video, false,
            IPAddress.Loopback, IPAddress.Loopback, Ct);
        using var response = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, Ct);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(producer.Task.IsCompleted);
    }

    public void Dispose()
    {
        producer.TrySetResult();
        client.Dispose();
        deadline.Dispose();
        folder.Delete(true);
    }
}
