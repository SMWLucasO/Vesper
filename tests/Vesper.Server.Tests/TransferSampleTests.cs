using System.Net;
using System.Net.Sockets;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Vesper.Server.Tests;

public sealed class TransferSampleTests
{
    [Theory]
    [InlineData(88)]
    [InlineData(136)]
    public void ReadsSharedCountersAndDistinguishesUnavailableTimesFromZero(int size)
    {
        var buffer = new byte[size];
        Array.Fill(buffer, (byte)0xab);
        WriteUInt32LittleEndian(buffer.AsSpan(20), 11_000);
        WriteUInt32LittleEndian(buffer.AsSpan(28), 4_344);
        WriteUInt32LittleEndian(buffer.AsSpan(32), 14_480);
        WriteUInt32LittleEndian(buffer.AsSpan(36), 317_824);
        WriteUInt64LittleEndian(buffer.AsSpan(48), 9_000_000_000);
        WriteUInt32LittleEndian(buffer.AsSpan(68), 153_488);
        WriteUInt32LittleEndian(buffer.AsSpan(80), 13);
        buffer[84] = 2;
        if (size == 136)
        {
            WriteUInt32LittleEndian(buffer.AsSpan(92), 0);
            WriteUInt32LittleEndian(buffer.AsSpan(108), 18_200);
            WriteUInt32LittleEndian(buffer.AsSpan(124), 721);
        }

        var sample = Assert.IsType<TransferSample>(TransferSample.Decode(buffer));
        var (bytes, retransmitted, rtt, window, timeouts) = sample;
        Assert.Equal(9_000_000_000UL, bytes);
        Assert.Equal(153_488U, retransmitted);
        Assert.Equal(11_000U, rtt);
        Assert.Equal(317_824U, window);
        Assert.Equal(13U, timeouts);
        Assert.Equal(4_344U, sample.BytesInFlight);
        Assert.Equal(14_480U, sample.CongestionWindow);
        Assert.Equal(2, sample.SynRetransmits);
        Assert.Equal(size == 136 ? 0U : (uint?)null, sample.ReceiveLimitedMs);
        Assert.Equal(size == 136 ? 18_200U : (uint?)null, sample.CongestionLimitedMs);
        Assert.Equal(size == 136 ? 721U : (uint?)null, sample.SenderLimitedMs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(87)]
    [InlineData(135)]
    [InlineData(137)]
    public void RejectsIncompleteOrUnknownStructures(int length) =>
        Assert.Null(TransferSample.Decode(new byte[length]));

    [Fact]
    public async Task SamplesAnEstablishedLoopbackSocketAndHandlesClosure()
    {
        Assert.Null(TransferSample.Read(null));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, limit.Token);
        using var peer = await listener.AcceptTcpClientAsync(limit.Token);
        var payload = new byte[4096];
        await peer.GetStream().WriteAsync(payload, limit.Token);
        await client.GetStream().ReadExactlyAsync(payload, limit.Token);

        var socket = peer.Client;
        var sample = TransferSample.Read(socket);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
        {
            Assert.NotNull(sample);
            Assert.True(sample.BytesOut >= (ulong)payload.Length);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            {
                Assert.NotNull(sample.ReceiveLimitedMs);
                Assert.NotNull(sample.CongestionLimitedMs);
                Assert.NotNull(sample.SenderLimitedMs);
            }
        }
        else Assert.Null(sample);
        peer.Dispose();
        Assert.Null(TransferSample.Read(socket));
    }
}
