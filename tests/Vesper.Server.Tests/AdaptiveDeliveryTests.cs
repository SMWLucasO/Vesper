using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Vesper.Server.Tests;

public sealed class AdaptiveDeliveryTests
{
    [Fact]
    public void UpgradesRequireSustainedHeadroomAndLossCutsBitrateImmediately()
    {
        var abr = new AdaptiveDelivery();
        static void Good(AdaptiveDelivery path) => path.Observe(500_000, TimeSpan.FromMilliseconds(150), null, null);
        Good(abr);
        Good(abr);
        Assert.Equal(2000, abr.VideoKbps);
        Good(abr);
        Assert.Equal(4500, abr.VideoKbps);
        Good(abr);
        Good(abr);
        Good(abr);
        Assert.Equal(10000, abr.VideoKbps);
        var before = new TransferSample(1_000_000, 0, 1000, 1000, 0);
        abr.Observe(2_000_000, TimeSpan.FromSeconds(1), before, before with { BytesOut = 3_000_000, Timeouts = 1 });
        Assert.Equal(4500, abr.VideoKbps);
        abr.Observe(500_000, TimeSpan.FromSeconds(2), null, null);
        Assert.Equal(2000, abr.VideoKbps);
    }

    [Fact]
    public void BackpressureAndFlushesIntoTheSendQueueDoNotIndicateLinkSpeed()
    {
        var abr = new AdaptiveDelivery();
        var before = new TransferSample(1000, 0, 1000, 1000, 0) { ReceiveLimitedMs = 0 };
        for (int i = 0; i < 10; i++) abr.Observe(1_000_000, TimeSpan.FromMilliseconds(1), before, before);
        Assert.Equal(2000, abr.VideoKbps);
        for (int i = 0; i < 6; i++)
            abr.Observe(500_000, TimeSpan.FromMilliseconds(100), before, before with { BytesOut = 501_000 });
        Assert.Equal(10000, abr.VideoKbps);
        abr.Observe(500_000, TimeSpan.FromSeconds(9), before, before with { BytesOut = 501_000, ReceiveLimitedMs = 8950 });
        Assert.Equal(10000, abr.VideoKbps);
        // Delivering an apparent 40 Mbps with 95% retransmitted is not a fast link.
        abr.Observe(500_000, TimeSpan.FromMilliseconds(100), before, before with { BytesOut = 501_000, Retransmitted = 475_000 });
        Assert.Equal(2000, abr.VideoKbps);
    }

    [Fact]
    public void SplicesRespectPerPidPayloadCountersAndRollover()
    {
        var continuity = new TransportContinuity();
        var packet = new byte[188];
        Random.Shared.NextBytes(packet);
        var data = packet[4..];
        packet[0] = 0x47;
        packet[1] = 0x41;
        packet[2] = 0;
        for (int i = 0; i < 20; i++)
        {
            packet[3] = 0x3c;
            continuity.Rewrite(packet);
            Assert.Equal(0x30 | (i & 15), packet[3]);
            packet[3] = 0x2a;
            continuity.Rewrite(packet);
            Assert.Equal(0x20 | (i & 15), packet[3]);
            Assert.Equal(data, packet[4..]);
        }
        packet[2] = 1;
        packet[3] = 0x1d;
        continuity.Rewrite(packet);
        Assert.Equal(0x10, packet[3]);
        Assert.Throws<InvalidDataException>(() => continuity.Rewrite(packet[..187]));
        packet[0] = 0;
        Assert.Throws<InvalidDataException>(() => continuity.Rewrite(packet));
    }

    [Fact]
    public async Task EachSegmentNeedsEveryVariantBeforeItsPublication()
    {
        var folder = Directory.CreateTempSubdirectory("Vesper-Variants-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var writer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var video = new SegmentedVideo(folder.FullName, writer.Task, adaptive: true);
            for (int i = 0; i < 3; i++)
            {
                Directory.CreateDirectory(Path.Combine(folder.FullName, i.ToString()));
                File.WriteAllBytes(video.SegmentPath(0, i), [1]);
            }
            File.WriteAllBytes(video.SegmentPath(1, 0), [1]);
            var ready = video.WaitForBufferAsync(false, timeout.Token);
            Assert.False(ready.IsCompleted);
            File.WriteAllBytes(video.SegmentPath(1, 2), [1]);
            File.WriteAllBytes(video.SegmentPath(1, 1), [1]);
            await ready;
            File.WriteAllBytes(video.SegmentPath(2, 2), [1]);
            writer.SetResult();
            await Assert.ThrowsAsync<IOException>(() => video.WaitForPartAsync(2, timeout.Token));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(true, true, "Cookie", 206)]
    [InlineData(true, false, "Cookie", 404)]
    [InlineData(true, true, "User-Agent", 400)]
    [InlineData(false, true, "Cookie", 400)]
    public async Task DlnaAcceptsOpaqueCookieOnlyOnAnAuthorizedMediaRequest(bool dlna, bool valid, string field, int code)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = limit.Token;
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, [1, 2, 3], ct);
            await using var server = await MediaServer.StartAsync(path, "video/mp4", IPAddress.Loopback,
                IPAddress.Loopback, ct, closeResponse: dlna);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, server.Url.Port, ct);
            using var stream = client.GetStream();
            string target = valid ? server.Url.AbsolutePath : "/unrelated";
            string get = $"GET {target} HTTP/1.1\r\nHost: {server.Url.Authority}\r\nRange: bytes=0-\r\n" +
                $"{field}: tv=\u00ff\u00fd\u0081\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.Latin1.GetBytes(get), ct);
            using var response = new MemoryStream();
            await stream.CopyToAsync(response, ct);
            var bytes = response.ToArray();
            Assert.StartsWith($"HTTP/1.1 {code} ", Encoding.Latin1.GetString(bytes));
            if (code == 206) Assert.Equal(new byte[] { 1, 2, 3 }, bytes[^3..]);
            else Assert.Equal(0, server.BytesSent);
        }
        finally { File.Delete(path); }
    }
}
