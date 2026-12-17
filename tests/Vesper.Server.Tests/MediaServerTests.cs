using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Xunit.Abstractions;

namespace Vesper.Server.Tests;

public sealed class MediaServerTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"Private name {Guid.NewGuid():N}.MP4");
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseProxy = false });

    public void Dispose()
    {
        _client.Dispose();
        File.Delete(_path);
    }

    private Task<MediaServer> StartAsync(IPAddress? receiver = null, CancellationToken ct = default)
        => MediaServer.StartAsync(_path, MediaServer.ContentTypeFor(_path), IPAddress.Loopback,
            receiver ?? IPAddress.Loopback, ct);

    [Fact]
    public async Task StreamsOnlySelectedFileWithDlnaAndCastHeaders()
    {
        var source = new byte[1_048_579];
        Random.Shared.NextBytes(source);
        await File.WriteAllBytesAsync(_path, source);
        await using var server = await StartAsync();
        Assert.Equal("127.0.0.1", server.Url.Host);
        Assert.DoesNotContain("Private", server.Url.AbsolutePath);
        Assert.EndsWith(".mp4", server.Url.AbsolutePath);
        Assert.False(server.HasRequests);

        using var head = await _client.SendAsync(new(HttpMethod.Head, server.Url));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(source.Length, head.Content.Headers.ContentLength);
        Assert.Equal("video/mp4", head.Content.Headers.ContentType?.MediaType);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Contains("bytes", head.Headers.AcceptRanges);
        Assert.Equal("Streaming", head.Headers.GetValues("transferMode.dlna.org").Single());
        Assert.Contains("DLNA.ORG_OP=01", head.Headers.GetValues("contentFeatures.dlna.org").Single());
        Assert.True(server.HasRequests);
        Assert.Equal(0, server.BytesSent);

        using var get = await _client.GetAsync(server.Url);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("*", get.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal(source, await get.Content.ReadAsByteArrayAsync());
        Assert.Equal(source.Length, server.BytesSent);
    }

    [Fact]
    public async Task LegacyRendererCanReuseTheHeadConnectionForVideo()
    {
        await File.WriteAllBytesAsync(_path, [1, 2, 3]);
        await using var server = await MediaServer.StartAsync(_path, "video/mp4", IPAddress.Loopback,
            IPAddress.Loopback, closeResponse: true);
        using var head = await _client.SendAsync(new(HttpMethod.Head, server.Url));
        Assert.False(head.Headers.ConnectionClose == true);
        Assert.Equal(0, server.BytesSent);
        using var get = await _client.GetAsync(server.Url);
        Assert.True(get.Headers.ConnectionClose);
        Assert.Equal(new byte[] { 1, 2, 3 }, await get.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task HandlesParallelSeeksAndClipsToEof()
    {
        const int length = 400_101;
        var source = new byte[length];
        Random.Shared.NextBytes(source);
        await File.WriteAllBytesAsync(_path, source);
        await using var server = await StartAsync();

        async Task ReadRange(string range, int offset, int last)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
            request.Headers.Range = RangeHeaderValue.Parse(range);
            using var result = await _client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, result.StatusCode);
            Assert.Equal($"bytes {offset}-{last}/{length}", result.Content.Headers.ContentRange?.ToString());
            Assert.Equal(last - offset + 1, result.Content.Headers.ContentLength);
            Assert.Equal(source[offset..(last + 1)], await result.Content.ReadAsByteArrayAsync());
        }

        await Task.WhenAll(
            ReadRange("bytes=0-1", 0, 1),
            ReadRange("bytes=2-301234", 2, 301234),
            ReadRange("bytes=400100-", 400100, 400100),
            ReadRange("bytes=-12", 400089, 400100),
            ReadRange("bytes=-999999", 0, 400100),
            ReadRange("bytes=4-9223372036854775807", 4, 400100));
        Assert.Equal(2 + 301233 + 1 + 12 + length + (length - 4), server.BytesSent);
    }

    [Theory]
    [InlineData(0, "bytes=0-")]
    [InlineData(5, "bytes=-0")]
    [InlineData(5, "bytes=5-6")]
    [InlineData(5, "bytes=5000000000-")]
    public async Task OutOfBoundsReturns416(int length, string range)
    {
        await File.WriteAllBytesAsync(_path, new byte[length]);
        await using var server = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
        request.Headers.Range = RangeHeaderValue.Parse(range);
        using var result = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, result.StatusCode);
        Assert.Equal($"bytes */{length}", result.Content.Headers.ContentRange?.ToString());
        Assert.Empty(await result.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, server.BytesSent);
    }

    [Fact]
    public async Task HeadCanProbeARangeWithoutReadingData()
    {
        await File.WriteAllBytesAsync(_path, new byte[123]);
        await using var server = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Head, server.Url);
        request.Headers.Range = new RangeHeaderValue(10, null);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("bytes 10-122/123", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(113, response.Content.Headers.ContentLength);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, server.BytesSent);
    }

    [Theory]
    [InlineData("bytes=garbage")]
    [InlineData("bytes=1-2,4-5")]
    [InlineData("frames=2-3")]
    public async Task UnsupportedRangeFallsBackToCompleteResponse(string value)
    {
        await File.WriteAllTextAsync(_path, "12345678");
        await using var server = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
        request.Headers.TryAddWithoutValidation("Range", value);
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentRange);
        Assert.Equal("12345678", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RejectsWrongPeerInvalidTokenAndUnsafeMethods()
    {
        await File.WriteAllTextAsync(_path, "video");
        await using var wrong = await StartAsync(IPAddress.Parse("127.0.0.2"));
        using var blocked = await _client.GetAsync(wrong.Url);
        Assert.Equal(HttpStatusCode.NotFound, blocked.StatusCode);
        Assert.False(wrong.HasRequests);
        await using var valid = await StartAsync();
        Assert.NotEqual(wrong.Url.AbsolutePath, valid.Url.AbsolutePath);
        foreach (var path in new[] { "/", "/video.mp4", wrong.Url.AbsolutePath, valid.Url.AbsolutePath + ".bak" })
        {
            using var result = await _client.GetAsync(new Uri(valid.Url, path));
            Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
        }
        using var post = await _client.PostAsync(valid.Url, null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        Assert.False(valid.HasRequests);
        Assert.Equal(0, valid.BytesSent);
    }

    [Fact]
    public async Task AllowsCastPreflight()
    {
        await File.WriteAllTextAsync(_path, "video");
        await using var server = await StartAsync();
        using var options = new HttpRequestMessage(HttpMethod.Options, server.Url);
        options.Headers.Add("Origin", "https://www.gstatic.com");
        options.Headers.Add("Access-Control-Request-Method", "GET");
        options.Headers.Add("Access-Control-Request-Headers", "Range");
        using var result = await _client.SendAsync(options);
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        Assert.Equal("*", result.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("Range", result.Headers.GetValues("Access-Control-Allow-Headers").Single());
        Assert.Equal(0, server.BytesSent);
    }

    [Fact]
    public async Task StartupRejectsMissingFileWildcardAddressAndCancellation()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => StartAsync());
        await File.WriteAllTextAsync(_path, "video");
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            MediaServer.StartAsync(_path, "video/mp4", IPAddress.Any, IPAddress.Loopback, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartAsync(ct: new(true)));
    }

    [Fact]
    public async Task OnlyAnAbortedVideoGetQualifiesForRecoveryUntilTheNextRangeRequest()
    {
        const long length = 128L << 20;
        using (var file = File.Create(_path))
            file.SetLength(length);
        await using var server = await MediaServer.StartAsync(_path, "video/mp4", IPAddress.Loopback,
            IPAddress.Loopback, closeResponse: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using (var get = await _client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token))
        {
            get.EnsureSuccessStatusCode();
            Assert.Equal(0, server.InterruptedTransfer);
            Assert.True(server.InspectTransfer() is { Id: 1, Offset: 0, Length: length, Interrupted: false });
        }
        while (server.InterruptedTransfer == 0) await Task.Delay(20, limit.Token);
        Assert.True(server.InspectTransfer() is { Id: 1, Interrupted: true });

        using var head = await _client.SendAsync(new(HttpMethod.Head, server.Url), limit.Token);
        Assert.Equal(1, server.InterruptedTransfer);
        using var request = new HttpRequestMessage(HttpMethod.Get, server.Url);
        request.Headers.Range = new RangeHeaderValue(length - 100, null);
        using var response = await _client.SendAsync(request, limit.Token);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(0, server.InterruptedTransfer);
        var current = server.InspectTransfer();
        Assert.True(current is { Id: 2, Length: 100, Interrupted: false });
        Assert.Equal(length - 100, current.Offset);
    }

    [Fact]
    public async Task StopInterruptsAPausedTransferAndReleasesFile()
    {
        using (var file = File.Create(_path))
            file.SetLength(64L << 20);
        await using var server = await StartAsync();
        using var response = await _client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
        {
            var sample = server.SampleTransfer();
            Assert.NotNull(sample);
            Assert.True(sample.BytesOut > 0);
        }
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(server.BytesSent < (64L << 20));
        using var exclusive = File.Open(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData("movie.MKV", "video/x-matroska")]
    [InlineData("movie.MP4", "video/mp4")]
    [InlineData("movie.m4v", "video/mp4")]
    [InlineData("movie.webm", "video/webm")]
    [InlineData("movie", "application/octet-stream")]
    public void MapsCommonTypes(string path, string expected) => Assert.Equal(expected, MediaServer.ContentTypeFor(path));

    [Fact]
    public async Task LoopbackThroughput()
    {
        const int megabytes = 64;
        await using (var file = File.Create(_path))
        {
            var chunk = new byte[1 << 20];
            Random.Shared.NextBytes(chunk);
            for (int i = 0; i < megabytes; ++i)
                await file.WriteAsync(chunk);
        }
        var timer = Stopwatch.StartNew();
        await using var server = await StartAsync();
        output.WriteLine($"Server startup {timer.Elapsed.TotalMilliseconds:F2} ms");
        for (int round = 0; round < 3; round++)
        {
            timer.Restart();
            using var response = await _client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync();
            var firstByte = await stream.ReadAsync(new byte[1]);
            var startup = timer.Elapsed.TotalMilliseconds;
            Assert.Equal(1, firstByte);
            await stream.CopyToAsync(Stream.Null);
            output.WriteLine($"{megabytes} MiB in {timer.Elapsed.TotalMilliseconds:F1} ms, " +
                             $"{megabytes * 8.388608 / timer.Elapsed.TotalSeconds:F0} Mbps, first byte {startup:F2} ms");
        }
        Assert.Equal(3L * megabytes << 20, server.BytesSent);
    }
}
