using System.Net;
using System.Net.Http.Headers;

namespace Vesper.Server.Tests;

public sealed class SegmentedVideoTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Vesper-StreamTest-");
    private readonly TaskCompletionSource producer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HttpClient client = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
    private SegmentedVideo Video => new(folder.FullName, producer.Task);

    private Task<MediaServer> StartAsync(bool hls = false, IPAddress? peer = null) =>
        MediaServer.StartProgressiveAsync(Video, hls, IPAddress.Loopback, peer ?? IPAddress.Loopback, deadline.Token);

    private void Publish(string filename, byte[] payload)
    {
        string path = Path.Combine(folder.FullName, filename);
        File.WriteAllBytes(path + ".tmp", payload);
        File.Move(path + ".tmp", path, true);
    }

    private void PublishWindow(int count, bool end = false)
    {
        var playlist = new System.Text.StringBuilder("#EXTM3U\r\n#EXT-X-PLAYLIST-TYPE:EVENT\r\n");
        for (int i = 0; i < count; ++i)
            playlist.Append($"#EXTINF:2,\r\npart{i:D8}.ts\r\n");
        if (end) playlist.Append("#EXT-X-ENDLIST\r\n");
        Publish("video.m3u8", System.Text.Encoding.UTF8.GetBytes(playlist.ToString()));
    }

    [Fact]
    public async Task ContinuousStreamCanDistinguishADeadGetFromACompletedOne()
    {
        Publish("part00000000.ts", [0x47]);
        await using var server = await StartAsync();
        using (var probe = new HttpClient(new SocketsHttpHandler { UseProxy = false, MaxResponseDrainSize = 0 }))
        using (var response = await probe.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, deadline.Token))
        {
            response.EnsureSuccessStatusCode();
            Assert.Equal(0, server.InterruptedTransfer);
        }
        while (server.InterruptedTransfer == 0) await Task.Delay(20, deadline.Token);
        Assert.Equal(1, server.InterruptedTransfer);
        producer.SetResult();
        Assert.Equal(new byte[] { 0x47 }, await client.GetByteArrayAsync(server.Url, deadline.Token));
        Assert.Equal(0, server.InterruptedTransfer);
        Assert.Equal(2, server.InspectTransfer()?.Id);
    }

    [Fact]
    public async Task HlsWaitsForFourthEntryEvenAfterFourthPartIsRenamed()
    {
        for (int i = 0; i < 4; ++i) Publish($"part{i:D8}.ts", [0x47]);
        PublishWindow(3);
        var ready = Video.WaitForBufferAsync(true, deadline.Token);
        Assert.False(ready.IsCompleted);
        Publish("video.m3u8", "#EXTM3U\r\n\r\npart00000000.ts\r\npart00000001.ts\r\npart00000001.ts\r\npart00000003.ts\r\n"u8.ToArray());
        await Task.Delay(100, deadline.Token);
        Assert.False(ready.IsCompleted);
        PublishWindow(4);
        await ready;
        Assert.False(producer.Task.IsCompleted);
    }

    [Fact]
    public async Task HlsRechecksLockedPlaylistAndWaitsForEveryPart()
    {
        PublishWindow(4);
        Publish("part00000000.ts", [0x47]);
        Publish("part00000001.ts", [0x47]);
        Publish("part00000003.ts", [0x47]);
        Task ready;
        using (File.Open(Path.Combine(folder.FullName, "video.m3u8"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ready = Video.WaitForBufferAsync(true, deadline.Token);
            Assert.False(ready.IsCompleted);
        }
        await Task.Delay(100, deadline.Token);
        Assert.False(ready.IsCompleted);
        Publish("part00000002.ts", [0x47]);
        await ready;
    }

    [Fact]
    public async Task ShortClipCanStartAfterTemporaryPlaylistLockIsReleased()
    {
        Publish("part00000000.ts", [0x47]);
        PublishWindow(1, end: true);
        producer.SetResult();
        Task ready;
        using (File.Open(Path.Combine(folder.FullName, "video.m3u8"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ready = Video.WaitForBufferAsync(true, deadline.Token);
            Assert.False(ready.IsFaulted);
        }
        await ready;
    }

    [Fact]
    public async Task IncompleteShortPlaylistDoesNotCountAsReady()
    {
        Publish("part00000000.ts", [0x47]);
        PublishWindow(1);
        producer.SetResult();
        await Assert.ThrowsAsync<IOException>(() => Video.WaitForBufferAsync(true, deadline.Token));
    }

    [Fact]
    public async Task FailureWhileWaitingForPlaylistReachesCallerEvenWithAllFilesPresent()
    {
        for (int i = 0; i < 4; ++i) Publish($"part{i:D8}.ts", [0x47]);
        PublishWindow(3);
        var ready = Video.WaitForBufferAsync(true, deadline.Token);
        producer.SetException(new IOException("Disk full"));
        var failure = await Assert.ThrowsAsync<IOException>(() => ready);
        Assert.Equal("Disk full", failure.Message);
        await Assert.ThrowsAsync<IOException>(() => Video.WaitForBufferAsync(false, deadline.Token));
    }

    [Fact]
    public async Task CancellationWinsEvenIfVideoWasAlreadyReady()
    {
        for (int i = 0; i < 4; ++i) Publish($"part{i:D8}.ts", [0x47]);
        PublishWindow(4, end: true);
        producer.SetResult();
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Video.WaitForBufferAsync(true, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Video.WaitForBufferAsync(false, cancelled));
    }

    [Fact]
    public async Task ContinuousStreamHandlesHeadAbortedProbeAndLateSegments()
    {
        var first = new byte[28433];
        Random.Shared.NextBytes(first);
        Publish("part00000000.ts", first);
        var ready = Video.WaitForBufferAsync(false, deadline.Token);
        Assert.False(ready.IsCompleted);
        Publish("part00000001.ts", [1, 2]);
        await ready;
        await using var server = await StartAsync();
        Assert.EndsWith(".ts", server.Url.AbsolutePath);
        using var head = await client.SendAsync(new(HttpMethod.Head, server.Url), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal("video/mp2t", head.Content.Headers.ContentType?.MediaType);
        Assert.Contains("none", head.Headers.AcceptRanges);
        Assert.Contains("DLNA.ORG_OP=00;DLNA.ORG_CI=1", head.Headers.GetValues("contentFeatures.dlna.org").Single());
        Assert.Equal(0, server.BytesSent);
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, null);
        using (var probe = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
            Assert.Null(probe.Content.Headers.ContentLength);
            var prefix = new byte[64];
            await (await probe.Content.ReadAsStreamAsync()).ReadExactlyAsync(prefix, deadline.Token);
            Assert.Equal(first[..64], prefix);
        }

        using var response = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        var copy = new byte[first.Length + 2];
        await stream.ReadExactlyAsync(copy, deadline.Token);
        Assert.Equal(first, copy[..first.Length]);
        Assert.Equal(new byte[] { 1, 2 }, copy[^2..]);
        var end = new byte[2];
        var read = stream.ReadExactlyAsync(end, deadline.Token);
        Assert.False(read.IsCompleted);
        Publish("part00000002.ts", [3, 4]);
        producer.SetResult();
        await read;
        Assert.Equal(new byte[] { 3, 4 }, end);
        Assert.Equal(0, await stream.ReadAsync(end, deadline.Token));
        using var hidden = await client.GetAsync(new Uri(server.Url, "part00000000.ts"));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task CastGetsFreshPlaylistsAndOnlyCompleteAuthorizedParts()
    {
        var initial = "#EXTM3U\n#EXTINF:2,\npart00000000.ts\n"u8.ToArray();
        Publish("video.m3u8", initial);
        Publish("part00000000.ts", [9, 8, 7, 6, 5]);
        Publish("part00000001.ts.tmp", [1]);
        Publish("private.txt", [4]);
        await using var server = await StartAsync(true);
        Assert.EndsWith(".m3u8", server.Url.AbsolutePath);
        using var res = await client.GetAsync(server.Url);
        Assert.Equal("application/vnd.apple.mpegurl", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(initial, await res.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, server.BytesSent);
        foreach (var name in new[] { "private.txt", "part00000001.ts.tmp", "part00000001.ts", "part-0000001.ts",
                     "part00000000.ts.bak", "part00000000.ts/", "../part00000000.ts", "/part00000000.ts" })
        {
            using var invalid = await client.GetAsync(new Uri(server.Url, name));
            Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        }
        await using var wrong = await StartAsync(true, IPAddress.Parse("127.0.0.2"));
        using var blocked = await client.GetAsync(new Uri(wrong.Url, "part00000000.ts"));
        Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
        Publish("video.m3u8", [.. initial, .. "#EXT-X-ENDLIST\n"u8]);
        producer.SetResult();
        Assert.Contains("#EXT-X-ENDLIST", await client.GetStringAsync(server.Url));
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(1, 3);
        using var part = await client.GetAsync(new Uri(server.Url, "part00000000.ts"));
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("*", part.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("video/mp2t", part.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 8, 7, 6 }, await part.Content.ReadAsByteArrayAsync());
        Assert.Equal(3, server.BytesSent);
    }

    [Fact]
    public async Task BufferWaitExitsOnFailureOrCancellation()
    {
        using var cancelled = new CancellationTokenSource();
        var pending = Video.WaitForBufferAsync(true, cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        producer.SetException(new IOException("Out of space"));
        var failure = await Assert.ThrowsAsync<IOException>(() => Video.WaitForBufferAsync(false, deadline.Token));
        Assert.Equal("Out of space", failure.Message);
    }

    [Fact]
    public async Task OnePartVideoCanStartAfterSuccessfulCompletion()
    {
        Publish("part00000000.ts", [0x47]);
        Publish("video.m3u8", "#EXTM3U\n#EXTINF:1,\npart00000000.ts\n#EXT-X-ENDLIST\n"u8.ToArray());
        producer.SetResult();
        await Video.WaitForBufferAsync(true, deadline.Token);
        await Video.WaitForBufferAsync(false, deadline.Token);
        await using var server = await StartAsync();
        Assert.Equal(new byte[] { 0x47 }, await client.GetByteArrayAsync(server.Url));
    }

    [Fact]
    public async Task StopInterruptsWaitingForEncoder()
    {
        Publish("part00000000.ts", [0x47]);
        await using var server = await StartAsync();
        using var request = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(producer.Task.IsCompleted);
    }

    public void Dispose()
    {
        deadline.Dispose();
        producer.TrySetResult();
        client.Dispose();
        folder.Delete(true);
    }
}
