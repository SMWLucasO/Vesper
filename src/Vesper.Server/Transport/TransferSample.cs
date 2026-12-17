using System.Net.Sockets;
using System.Runtime.CompilerServices;
using static System.Buffers.Binary.BinaryPrimitives;

[assembly: InternalsVisibleTo("Vesper.Server.Tests")]

namespace Vesper.Server;

/// <summary>Windows socket counters for the latest active media GET, independent of Kestrel's write queue.</summary>
public sealed record TransferSample(ulong BytesOut, uint Retransmitted, uint RoundTripUs, uint ReceiveWindow, uint Timeouts)
{
    public uint BytesInFlight { get; init; }
    public uint CongestionWindow { get; init; }
    public byte SynRetransmits { get; init; }

    // Cumulative time per TCP connection. Null means the OS only supplied
    // TCP_INFO_v0. A zero from v1 is a real measurement.
    public uint? ReceiveLimitedMs { get; init; }
    public uint? CongestionLimitedMs { get; init; }
    public uint? SenderLimitedMs { get; init; }

    private const int V0Size = 88;
    private const int V1Size = 136;

    internal static TransferSample? Read(Socket? socket)
    {
        if (socket is null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return null;
        // Providers can reject a newer structure even if Windows supports it.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) && Query(socket, 1, V1Size) is { } sample)
            return sample;
        return Query(socket, 0, V0Size);
    }

    private static TransferSample? Query(Socket socket, int version, int size)
    {
        try
        {
            // mstcpip.h SIO_TCP_INFO _WSAIORW(IOC_VENDOR,39). The socket belongs
            // to Kestrel and can be closed at any point, including during this read.
            const int tcpInfo = unchecked((int)0xd8000027);
            var data = new byte[size];
            return socket.IOControl(tcpInfo, BitConverter.GetBytes(version), data) == size ? Decode(data) : null;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    internal static TransferSample? Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length is not (V0Size or V1Size)) return null;
        // v1 extends the aligned v0 prefix. SndWnd is the peer's advertised
        // window. TimeoutEpisodes may encompass several retransmissions.
        bool v1 = data.Length == V1Size;
        return new(ReadUInt64LittleEndian(data[48..]), ReadUInt32LittleEndian(data[68..]),
            ReadUInt32LittleEndian(data[20..]), ReadUInt32LittleEndian(data[36..]), ReadUInt32LittleEndian(data[80..]))
        {
            BytesInFlight = ReadUInt32LittleEndian(data[28..]),
            CongestionWindow = ReadUInt32LittleEndian(data[32..]),
            SynRetransmits = data[84],
            ReceiveLimitedMs = v1 ? ReadUInt32LittleEndian(data[92..]) : null,
            CongestionLimitedMs = v1 ? ReadUInt32LittleEndian(data[108..]) : null,
            SenderLimitedMs = v1 ? ReadUInt32LittleEndian(data[124..]) : null
        };
    }
}
