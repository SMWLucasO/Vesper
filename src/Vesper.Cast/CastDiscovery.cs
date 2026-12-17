using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Vesper.Core;

namespace Vesper.Cast;

internal static class CastDiscovery
{
    private const string Service = "_googlecast._tcp.local";
    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);
    internal static readonly byte[] Query =
    [
        0,0, 0,0, 0,1, 0,0, 0,0, 0,0, 11, .. "_googlecast"u8, 4, .. "_tcp"u8,
        5, .. "local"u8, 0, 0,12, 0,1 // PTR, IN
    ];

    internal static async Task DiscoverAsync(Action<Receiver> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var addresses = new HashSet<IPAddress>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || !adapter.SupportsMulticast ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            try
            {
                foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
                    if (CastProvider.IsLocal(ip.Address)) addresses.Add(ip.Address);
            }
            catch (NetworkInformationException) { } // interface removed during discovery
        }
        var seen = new ConcurrentDictionary<IPAddress, byte>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        await Task.WhenAll(addresses.SelectMany(ip => new[]
        {
            // Legacy unicast replies still work when Windows has reserved
            // UDP 5353 exclusively. Also listen for multicast-only TVs.
            FindOnInterfaceAsync(ip, Group, false, Report, timeout.Token),
            FindOnInterfaceAsync(ip, Group, true, Report, timeout.Token)
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        void Report(Receiver receiver)
        {
            if (!IPAddress.IsLoopback(receiver.Address) && seen.TryAdd(receiver.Address, 0)) found(receiver);
        }
    }

    internal static async Task FindOnInterfaceAsync(IPAddress ip, IPEndPoint target, bool multicast,
        Action<Receiver> found, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            if (multicast)
            {
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, target.Port));
                udp.JoinMulticastGroup(target.Address, ip);
            }
            else udp.Client.Bind(new IPEndPoint(ip, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                await udp.SendAsync(Query, target, ct).ConfigureAwait(false);
                using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
                window.CancelAfter(TimeSpan.FromMilliseconds(1000 * (attempt + 1)));
                try
                {
                    while (!window.IsCancellationRequested)
                    {
                        var result = await udp.ReceiveAsync(window.Token).ConfigureAwait(false);
                        var sender = result.RemoteEndPoint.Address;
                        if (CastProvider.IsLocal(sender) && Parse(result.Buffer, sender) is { } receiver) found(receiver);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) { } // adapter does not support this mode
    }

    // Restrict the endpoint to the packet sender. A DNS record must not
    // redirect the player or the video URL to some other machine.
    internal static Receiver? Parse(ReadOnlySpan<byte> packet, IPAddress sender)
    {
        if (packet.Length < 12 || (packet[2] & 0x80) == 0) return null;
        try
        {
            int questions = Read16(packet[4..]);
            int records = Read16(packet[6..]) + Read16(packet[8..]) + Read16(packet[10..]);
            int offset = 12;
            for (int i = 0; i < questions; i++)
            {
                ReadName(packet, ref offset);
                offset += 4;
            }
            var devices = new Dictionary<string, Announcement>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < records; i++)
            {
                var name = ReadName(packet, ref offset);
                var header = packet.Slice(offset, 10);
                int type = Read16(header);
                int size = Read16(header[8..]);
                offset += 10;
                var data = packet.Slice(offset, size);
                int start = offset;
                offset += size;
                if ((Read16(header[2..]) & 0x7fff) != 1 || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) == 0) continue;
                if (type == 12)
                {
                    if (!name.Equals(Service, StringComparison.OrdinalIgnoreCase)) continue;
                    name = ReadName(packet, ref start);
                    if (start != offset) return null;
                }
                if (type is not (12 or 16 or 33) || !name.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase)) continue;
                if (!devices.TryGetValue(name, out var entry)) devices[name] = entry = new();
                if (type == 33 && size >= 6) entry.Port = Read16(data[4..]);
                if (type == 16)
                {
                    while (!data.IsEmpty)
                    {
                        var text = Encoding.UTF8.GetString(data.Slice(1, data[0]));
                        data = data[(1 + data[0])..];
                        if (text.StartsWith("fn=")) entry.Name = text[3..].Trim();
                        if (text.StartsWith("md=")) entry.Model = text[3..].Trim();
                        if (text.StartsWith("ca=") && uint.TryParse(text[3..], out var capabilities))
                            entry.Video = (capabilities & 1) != 0;
                    }
                }
            }
            foreach (var (key, entry) in devices)
            {
                if (!entry.Video || entry.Port < 1024) continue;
                string name = !string.IsNullOrEmpty(entry.Name) ? entry.Name :
                    !string.IsNullOrEmpty(entry.Model) ? entry.Model : key[..^(Service.Length + 1)];
                return CastProvider.Device(sender, entry.Port, string.Concat(name.Where(c => !char.IsControl(c))));
            }
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidDataException)
        {
            // Malformed or truncated datagram. Continue with the next one.
        }
        return null;
    }

    private sealed class Announcement
    {
        public int Port = CastProvider.DefaultPort;
        public bool Video = true;
        public string? Name, Model;
    }

    private static ushort Read16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16BigEndian(data);

    private static string ReadName(ReadOnlySpan<byte> packet, ref int offset)
    {
        int cursor = offset, pointerEnd = -1;
        var name = new StringBuilder();
        for (int steps = 0; steps < 128 && cursor < packet.Length; steps++)
        {
            int length = packet[cursor++];
            if (length == 0)
            {
                offset = pointerEnd < 0 ? cursor : pointerEnd;
                return name.ToString();
            }
            if ((length & 0xc0) == 0xc0)
            {
                if (pointerEnd < 0) pointerEnd = cursor + 1;
                cursor = Read16(packet[(cursor - 1)..]) & 0x3fff;
                continue;
            }
            if (length > 63 || name.Length + length > 255) break;
            if (name.Length > 0) name.Append('.');
            name.Append(Encoding.UTF8.GetString(packet.Slice(cursor, length)));
            cursor += length;
        }
        throw new InvalidDataException("Invalid mDNS name.");
    }
}
