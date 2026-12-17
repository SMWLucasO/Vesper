using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Vesper.Core;

namespace Vesper.Cast.Tests;

public sealed class ProtocolTests
{
    private static readonly IPAddress Sender = IPAddress.Parse("192.168.1.92");

    [Fact]
    public async Task FramingMatchesCastProtobufWireFormat()
    {
        byte[] expected =
        [
            0, 0, 0, 30, 8, 0, 18, 1, (byte)'A', 26, 1, (byte)'B', 34, 1, (byte)'C', 40, 0,
            50, 15, .. "{\"type\":\"PING\"}"u8
        ];
        Assert.Equal(expected, CastFrame.Encode("A", "B", "C", new { type = "PING" }).ToArray());
        var frame = await CastFrame.ReadAsync(new MemoryStream(expected), default);
        Assert.Equal("A", frame.Source);
        Assert.Equal("B", frame.Destination);
        Assert.Equal("C", frame.Namespace);
        Assert.Equal("PING", frame.Body.GetProperty("type").GetString());
    }

    [Fact]
    public async Task RejectsExcessiveFrameAndLengthPrefixedField()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CastFrame.ReadAsync(new MemoryStream([0x7f, 0xff, 0xff, 0xff]), default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CastFrame.ReadAsync(new MemoryStream([0, 0, 0, 2, 18, 0x7f]), default));
    }

    [Fact]
    public async Task DiscoverySendsCastQueryAndAcceptsUnicastReply()
    {
        using var tv = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Receiver? found = null;
        var discovery = CastDiscovery.FindOnInterfaceAsync(IPAddress.Loopback,
            (IPEndPoint)tv.Client.LocalEndPoint!, false, device =>
            {
                found = device;
                deadline.Cancel();
            }, deadline.Token);
        var query = await tv.ReceiveAsync(deadline.Token);
        Assert.Equal("0B5F676F6F676C6563617374045F746370056C6F63616C00000C0001",
            Convert.ToHexString(query.Buffer.AsSpan(12)));
        await tv.SendAsync(Response(5), query.RemoteEndPoint, deadline.Token);
        await discovery;
        Assert.Equal("Zolder 📺", found?.Name);
    }

    [Fact]
    public void CompressedMdnsRecordsPreserveUtf8NameAndPort()
    {
        var packet = Response(5);
        var receiver = CastDiscovery.Parse(packet, Sender);
        Assert.NotNull(receiver);
        Assert.Equal("Zolder 📺", receiver.Name);
        Assert.Equal(Sender, receiver.Address);
        Assert.Equal("cast://192.168.1.92:8010/", receiver.Endpoint.AbsoluteUri);
    }

    [Fact]
    public void DiscoveryFiltersAudioOnlyDevicesAndIgnoresQueriesAndGoodbyes()
    {
        Assert.Null(CastDiscovery.Parse(Response(4), Sender));
        Assert.Null(CastDiscovery.Parse(CastDiscovery.Query, Sender));
        Assert.Null(CastDiscovery.Parse(Response(5, 0), Sender));
    }

    [Fact]
    public void TruncationAndCyclicPointersAreIgnored()
    {
        var packet = Response(5);
        for (int i = 0; i < packet.Length; i++)
            Assert.Null(CastDiscovery.Parse(packet.AsSpan(0, i), Sender));
        packet[12] = 0xc0;
        packet[13] = 12;
        Assert.Null(CastDiscovery.Parse(packet, Sender));
    }

    [Theory]
    [InlineData("10.20.30.40", true)]
    [InlineData("192.168.2.3", true)]
    [InlineData("172.31.0.2", true)]
    [InlineData("172.32.0.2", false)]
    [InlineData("203.0.113.70", false)]
    [InlineData("224.0.0.251", false)]
    [InlineData("::1", false)]
    public void CastTlsIsLimitedToLocalIpv4(string address, bool expected) =>
        Assert.Equal(expected, CastProvider.IsLocal(IPAddress.Parse(address)));

    [Fact]
    public async Task CancelledDiscoveryStopsBeforeOpeningSockets()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new CastProvider().DiscoverAsync(_ => Assert.Fail(), cts.Token));
    }

    private static byte[] Response(int capabilities, byte lifetime = 60)
    {
        using var packet = new MemoryStream();
        packet.Write(CastDiscovery.Query);
        packet.GetBuffer()[2] = 0x84;
        packet.GetBuffer()[7] = 1;
        packet.GetBuffer()[11] = 2;
        byte instance = (byte)(packet.Length + 12);
        Record(12, 12, [3, .. "TV1"u8, 0xc0, 12]);
        Record(instance, 33, [0, 0, 0, 0, 0x1f, 0x4a, 2, .. "tv"u8, 0xc0, 29]);
        byte[] fn = Encoding.UTF8.GetBytes("fn=Zolder 📺");
        Record(instance, 16, [(byte)fn.Length, .. fn, 4, .. "ca="u8, (byte)('0' + capabilities)]);
        return packet.ToArray();

        void Record(byte pointer, byte type, byte[] data)
        {
            packet.Write([0xc0, pointer, 0, type, 0x80, 1, 0, 0, 0, lifetime]);
            Span<byte> size = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)data.Length);
            packet.Write(size);
            packet.Write(data);
        }
    }
}
