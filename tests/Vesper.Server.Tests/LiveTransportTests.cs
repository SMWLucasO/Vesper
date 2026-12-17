using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;

namespace Vesper.Server.Tests;

public sealed class LiveTransportTests : IDisposable
{
    private const int Size = 188;
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(8));
    private readonly HttpClient client = new(new SocketsHttpHandler { UseProxy = false, MaxResponseDrainSize = 0 });
    private CancellationToken Ct => deadline.Token;

    private static byte[] Packet(int pid, byte marker, ReadOnlySpan<byte> payload, bool randomAccess = false)
    {
        var packet = new byte[Size];
        packet[0] = 0x47;
        packet[1] = (byte)(0x40 | (pid >> 8));
        packet[2] = (byte)pid;
        packet[3] = 0x30;
        packet[4] = 1;
        packet[5] = randomAccess ? (byte)0x40 : (byte)0;
        payload.CopyTo(packet.AsSpan(6));
        packet[^1] = marker;
        return packet;
    }

    private static byte[] Tables(byte marker) =>
    [
        .. Packet(0, marker, [0, 0, 0xb0, 13, 0, 1, 0xc1, 0, 0, 0, 1, 0xf0, 0]),
        .. Packet(4096, marker, [0, 2, 0xb0, 23, 0, 1, 0xc1, 0, 0, 0xe1, 0, 0xf0, 0, 0x1b])
    ];
    private static byte[] Video(byte marker, bool key = false) => Packet(256, marker, [0, 0, 1, 0xe0], key);
    private static byte[] Audio(byte marker) => Packet(257, marker, [0, 0, 1, 0xc0], true);
    private static byte[] Group(byte marker) => [.. Tables(marker), .. Video(marker, true), .. Audio(marker)];

    [Fact]
    public async Task StartupNeedsVideoRandomAccessAndOnlyPublishesWholePackets()
    {
        var pipe = new Pipe();
        await using var input = pipe.Reader.AsStream();
        var transport = new LiveTransport();
        var pump = transport.PumpAsync(input, Ct);
        var ready = transport.WaitForBufferAsync(Ct);
        byte[] group = [.. Tables(1), .. Audio(1), .. Video(1, true)];
        await pipe.Writer.WriteAsync(group.AsMemory(0, group.Length - 1), Ct);
        await Task.Delay(20, Ct);
        Assert.False(ready.IsCompleted);
        Assert.False(transport.HasData);
        await pipe.Writer.WriteAsync(group.AsMemory(group.Length - 1), Ct);
        await ready;
        Assert.True(transport.HasData);
        Assert.False(pump.IsCompleted);
        byte[] received = new byte[group.Length + 100];
        var (next, count) = await transport.ReadAsync(-1, received, Ct);
        Assert.Equal(group, received[..count]);
        var more = transport.ReadAsync(next, received, Ct);
        Assert.False(more.IsCompleted);
        await pipe.Writer.WriteAsync(Audio(2), Ct);
        Assert.Equal(Audio(2), received[..(await more).Bytes]);
        await pipe.Writer.CompleteAsync();
        await pump;
        transport.Complete();
    }

    [Fact]
    public async Task FailedEncoderAttemptCanBeRetriedBeforeCompletion()
    {
        var transport = new LiveTransport();
        var wait = transport.WaitForBufferAsync(Ct);
        await transport.PumpAsync(new MemoryStream([.. Tables(0), .. Audio(0), .. Video(0)]), Ct);
        Assert.False(transport.HasData);
        Assert.False(wait.IsCompleted);
        var bytes = Group(1);
        await transport.PumpAsync(new Fragments(bytes), Ct);
        await wait;
        transport.Complete();
        var received = new byte[bytes.Length];
        var (next, count) = await transport.ReadAsync(-1, received, Ct);
        Assert.Equal(bytes.Length, count);
        Assert.Equal(bytes, received);
        Assert.Equal(0, (await transport.ReadAsync(next, received, Ct)).Bytes);
    }

    [Fact]
    public async Task CompletionReleasesEveryWaiterAndPreservesTheFirstError()
    {
        var transport = new LiveTransport();
        var ready = transport.WaitForBufferAsync(Ct);
        var read = transport.ReadAsync(-1, new byte[Size], Ct).AsTask();
        var error = new IOException("Encoder stopped");
        transport.Complete(error);
        transport.Complete();
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => ready));
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => read));
        Assert.False(transport.HasData);
        var empty = new LiveTransport();
        empty.Complete();
        await Assert.ThrowsAsync<IOException>(() => empty.WaitForBufferAsync(Ct));
    }

    [Fact]
    public async Task RejectsTruncatedAndMalformedTransportBeforeReadiness()
    {
        var transport = new LiveTransport();
        var badHeader = Video(1, true);
        badHeader[4] = 200;
        foreach (var bytes in new[] { Group(1)[..(Size * 3 - 1)], new byte[Size], badHeader })
            await Assert.ThrowsAsync<InvalidDataException>(() => transport.PumpAsync(new MemoryStream(bytes), Ct));
        Assert.False(transport.HasData);
    }

    [Fact]
    public async Task CancellingAProbeLeavesOtherReadersAndTheProducerRunning()
    {
        var transport = new LiveTransport(new ManualClock());
        using var stop = new CancellationTokenSource();
        var ready = transport.WaitForBufferAsync(stop.Token);
        var probe = transport.ReadAsync(-1, new byte[Size], stop.Token).AsTask();
        var other = transport.ReadAsync(-1, new byte[Size], Ct).AsTask();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ready);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
        await transport.PumpAsync(new MemoryStream(Group(3)), Ct);
        Assert.Equal(Size, (await other).Bytes);
        await transport.WaitForBufferAsync(Ct);
        transport.Complete();
    }

    [Fact]
    public async Task ReadersCatchUpIndependentlyAndStaleFramesCannotStartAConnection()
    {
        var clock = new ManualClock();
        var transport = new LiveTransport(clock);
        await transport.PumpAsync(new MemoryStream(Group(1)), Ct);
        byte[] received = new byte[Size * 16];
        var (slow, _) = await transport.ReadAsync(-1, received, Ct);
        await transport.PumpAsync(new MemoryStream(Video(2)), Ct);
        var (fast, count) = await transport.ReadAsync(slow, received, Ct);
        Assert.Equal(Video(2), received[..count]);
        clock.Now += 750;
        var joining = transport.ReadAsync(-1, new byte[Size], Ct);
        Assert.False(joining.IsCompleted);
        byte[] current = [.. Video(3), .. Audio(3), .. Group(4)];
        await transport.PumpAsync(new MemoryStream(current), Ct);
        Assert.Equal(Size, (await joining).Bytes);
        var resumed = await transport.ReadAsync(slow, received, Ct);
        Assert.Equal(Group(4), received[..resumed.Bytes]);
        var ongoing = await transport.ReadAsync(fast, received, Ct);
        Assert.Equal(current, received[..ongoing.Bytes]);
        Assert.Equal(resumed.Next, ongoing.Next);
    }

    [Fact]
    public async Task OverwritingTheRingNeverLeaksPartialOrOutOfOrderPackets()
    {
        var transport = new LiveTransport(new ManualClock());
        var padding = Video(7);
        using var source = new MemoryStream();
        source.Write(Group(0));
        for (int i = 4; i < 41_999; i++) source.Write(padding);
        source.Write(Group(8)); // The program tables straddle the ring boundary.
        source.Position = 0;
        await transport.PumpAsync(source, Ct);
        transport.Complete();
        var received = new byte[Size * 4];
        int used = 0;
        long cursor = 4; // Reader paused just after the first group.
        while (used < received.Length)
        {
            var chunk = await transport.ReadAsync(cursor, received.AsMemory(used), Ct);
            Assert.True(chunk.Bytes > 0);
            used += chunk.Bytes;
            cursor = chunk.Next;
        }
        Assert.Equal(Group(8), received);
    }

    [Theory]
    [InlineData("video/mp2t")]
    [InlineData("video/mp2ts")]
    public async Task AuthorizedHttpGetsUseLatestKeyframeAndContinueWithAudioAndVideo(string mime)
    {
        var transport = new LiveTransport(new ManualClock());
        await using var server = await MediaServer.StartLiveAsync(transport, IPAddress.Loopback, IPAddress.Loopback, Ct, mime);
        Assert.EndsWith(".ts", server.Url.AbsolutePath);
        using var head = await client.SendAsync(new(HttpMethod.Head, server.Url), Ct);
        Assert.Equal(mime, head.Content.Headers.ContentType?.MediaType);
        Assert.Contains("none", head.Headers.AcceptRanges);
        Assert.Contains("DLNA.ORG_OP=00", head.Headers.GetValues("contentFeatures.dlna.org").Single());
        using var hidden = await client.GetAsync(new Uri(server.Url, "part00000000.ts"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Null(server.InspectTransfer());
        await transport.PumpAsync(new MemoryStream([.. Group(0), .. Group(1)]), Ct);
        client.DefaultRequestHeaders.Range = new RangeHeaderValue(0, null);
        using var first = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Null(first.Content.Headers.ContentLength);
        Assert.True(first.Headers.ConnectionClose);
        await using var stream = await first.Content.ReadAsStreamAsync(Ct);
        byte[] group = new byte[4 * Size];
        await stream.ReadExactlyAsync(group, Ct);
        Assert.Equal(Group(1), group);
        byte[] update = [.. Video(2), .. Audio(2), .. Group(3)];
        await transport.PumpAsync(new MemoryStream(update), Ct);
        using var second = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.True(server.InspectTransfer() is { Id: 2, MaxRetrySeconds: null });
        transport.Complete();
        Assert.Equal(Group(3), await second.Content.ReadAsByteArrayAsync(Ct));
        var remaining = new byte[update.Length];
        await stream.ReadExactlyAsync(remaining, Ct);
        Assert.Equal(update, remaining);
        Assert.Equal(0, await stream.ReadAsync(group, Ct));
        Assert.Equal(group.Length * 2 + update.Length, server.BytesSent);
        Assert.Equal(0, server.InterruptedTransfer);
    }

    [Fact]
    public async Task LiveServerEnforcesPeerAndStopsWithoutClosingProducer()
    {
        var transport = new LiveTransport(new ManualClock());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => MediaServer.StartLiveAsync(transport,
            IPAddress.Loopback, IPAddress.Loopback, Ct, "text/html"));
        await using var denied = await MediaServer.StartLiveAsync(transport, IPAddress.Loopback, IPAddress.Parse("127.0.0.2"), Ct);
        using var invalid = await client.GetAsync(denied.Url, Ct);
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        Assert.False(denied.HasRequests);
        await using var server = await MediaServer.StartLiveAsync(transport, IPAddress.Loopback, IPAddress.Loopback, Ct);
        await transport.PumpAsync(new MemoryStream(Group(1)), Ct);
        using var watching = await client.GetAsync(server.Url, HttpCompletionOption.ResponseHeadersRead, Ct);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        await transport.PumpAsync(new MemoryStream(Group(2)), Ct);
        transport.Complete();
    }

    private sealed class ManualClock : TimeProvider
    {
        internal long Now { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    private sealed class Fragments(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => base.ReadAsync(buffer[..Math.Min(31, buffer.Length)], ct);
    }

    public void Dispose()
    {
        client.Dispose();
        deadline.Dispose();
    }
}
