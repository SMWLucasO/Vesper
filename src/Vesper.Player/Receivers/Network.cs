using System.Net;
using System.Net.Sockets;

namespace Vesper.Player;

public static class Network
{
    public static bool TryParseLocal(string text, out IPAddress address)
    {
        address = IPAddress.None;
        if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != text)
            return false;
        var b = ip.GetAddressBytes();
        if (b[0] != 10 && !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
            !(b[0] == 192 && b[1] == 168) && !(b[0] == 169 && b[1] == 254)) return false;
        address = ip;
        return true;
    }

    public static IPAddress RouteTo(IPAddress receiver)
    {
        // Ask the Windows routing table, including when both Ethernet and Wi-Fi are connected.
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Connect(receiver, 1900);
        return ((IPEndPoint)s.LocalEndPoint!).Address;
    }
}
