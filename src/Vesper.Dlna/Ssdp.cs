using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Vesper.Core;

namespace Vesper.Dlna;

internal sealed class Ssdp(Action<Receiver> found)
{
    private static readonly IPEndPoint Group = new(IPAddress.Parse("239.255.255.250"), 1900);
    private const string Renderer = "urn:schemas-upnp-org:device:MediaRenderer:1";
    private readonly ConcurrentDictionary<Uri, byte> _descriptions = new();
    private readonly ConcurrentDictionary<Uri, byte> _renderers = new();

    internal static async Task DiscoverAsync(Action<Receiver> found, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var search = new Ssdp(found);
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).Distinct();
        await Task.WhenAll(addresses.SelectMany(a => new[]
            {
                search.ProbeAsync(a, Group, timeout.Token),
                search.DiscoverVidaaAsync(a, timeout.Token)
            }))
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    internal static async Task<Receiver?> FindAsync(IPEndPoint device, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        Receiver? result = null;
        var search = new Ssdp(r =>
        {
            if (Interlocked.CompareExchange(ref result, r, null) is null)
                timeout.Cancel();
        });
        var ssdp = search.ProbeAsync(IPAddress.Any, device, timeout.Token);
        if (device.Port == Group.Port)
            await search.DescribeVidaaAsync(device.Address, timeout.Token).ConfigureAwait(false);
        await ssdp.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    // Some VIDAA versions answer their own discovery broadcast but ignore M-SEARCH.
    // Accept only a real AVTransport descriptor at the replying address.
    private async Task DiscoverVidaaAsync(IPAddress local, CancellationToken ct)
    {
        var responders = new HashSet<IPAddress>();
        var pending = new List<Task>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = true };
            var group = new IPEndPoint(IPAddress.Broadcast, 36671);
            await udp.SendAsync("HiSmart:discover"u8.ToArray(), group, ct).ConfigureAwait(false);
            await udp.SendAsync("{\"request\":\"discover\"}"u8.ToArray(), group, ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested && responders.Count < 16)
            {
                var response = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var address = response.RemoteEndPoint.Address;
                if (!IPAddress.IsLoopback(address) && !address.Equals(local) && responders.Add(address))
                    pending.Add(DescribeVidaaAsync(address, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) { }
        await Task.WhenAll(pending).ConfigureAwait(false);
    }

    // Both ports occur on VIDAA TVs. Don't make one wait for the other to time out.
    private Task DescribeVidaaAsync(IPAddress address, CancellationToken ct) =>
        Task.WhenAll(DescribeVidaaPortAsync(address, 18400, ct), DescribeVidaaPortAsync(address, 38400, ct));

    private async Task DescribeVidaaPortAsync(IPAddress address, int port, CancellationToken ct)
    {
        foreach (var path in new[] { "MediaServer/rendererdevicedesc.xml", "description.xml" })
        {
            if (ct.IsCancellationRequested || _renderers.Keys.Any(r => r.Host == address.ToString())) return;
            var uri = new Uri($"http://{address}:{port}/{path}");
            if (_descriptions.TryAdd(uri, 0)) await DescribeAsync(uri, address, ct).ConfigureAwait(false);
        }
    }

    private async Task ProbeAsync(IPAddress local, IPEndPoint target, CancellationToken ct)
    {
        var pending = new List<Task>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            if (target == Group)
            {
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
            }
            pending.Add(SendAsync(udp, target, ct));
            while (!ct.IsCancellationRequested)
            {
                var response = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var sender = response.RemoteEndPoint.Address;
                if (target == Group ? sender.Equals(local) || IPAddress.IsLoopback(sender) : !sender.Equals(target.Address))
                    continue;

                var uri = Location(response.Buffer, sender);
                if (uri is not null && _descriptions.Count < 64 && _descriptions.TryAdd(uri, 0))
                    pending.Add(DescribeAsync(uri, sender, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) { /* Another interface may still be reachable. */ }
        await Task.WhenAll(pending).ConfigureAwait(false);
    }

    private static async Task SendAsync(UdpClient udp, IPEndPoint target, CancellationToken ct)
    {
        try
        {
            // Repeat once for packet loss. Some older receivers require the multicast
            // HOST header even on a unicast search sent to a manually supplied address.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt != 0)
                    await Task.Delay(700, ct).ConfigureAwait(false);
                var host = attempt == 0 ? target : Group;
                var mx = host == Group ? "MX: 2\r\n" : "";
                // Some renderers only respond to ssdp:all, or advertise a newer device version.
                string[] targets = target == Group && attempt == 0
                    ? [Renderer, Upnp.Transport + "1"]
                    : [Renderer, "ssdp:all"];
                foreach (var st in targets)
                {
                    var message = $"M-SEARCH * HTTP/1.1\r\nHOST: {host}\r\nMAN: \"ssdp:discover\"\r\n"
                                + $"{mx}ST: {st}\r\nUSER-AGENT: Windows/10.0 UPnP/1.1 Vesper/1.0\r\n\r\n";
                    await udp.SendAsync(Encoding.ASCII.GetBytes(message), target, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) { /* Receive failed or finished first. */ }
        catch (SocketException) { }
    }

    internal static Uri? Location(byte[] bytes, IPAddress sender)
    {
        if (bytes.Length > 8192) return null;
        var lines = Encoding.ASCII.GetString(bytes).Split('\n');
        var status = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (status.Length < 2 || !status[0].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase)
            || status[1].Trim() != "200")
            return null;
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("LOCATION", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(line[(colon + 1)..].Trim(), UriKind.Absolute, out var url)
                && Upnp.IsDeviceUrl(url, sender))
                return url;
        }
        return null;
    }

    private async Task DescribeAsync(Uri location, IPAddress sender, CancellationToken ct)
    {
        // A sleeping Wi-Fi adapter can miss the first descriptor request. Only retry
        // the read-only GET. Playback commands have their own transport semantics.
        for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                var device = await GetRendererAsync(location, sender, ct).ConfigureAwait(false);
                if (device is not null && !ct.IsCancellationRequested && _renderers.TryAdd(device.Endpoint, 0))
                    found(device);
                return;
            }
            catch (XmlException) { return; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { }
        }
    }

    private static async Task<Receiver?> GetRendererAsync(Uri location, IPAddress sender, CancellationToken ct)
    {
        using var response = await Upnp.Http.GetAsync(location, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return ReadRenderer(Upnp.ReadXml(body), location, sender);
    }

    internal static Receiver? ReadRenderer(XDocument document, Uri location, IPAddress address)
    {
        var baseUri = location;
        if (Uri.TryCreate(document.Root?.Field("URLBase"), UriKind.Absolute, out var advertisedBase)
            && Upnp.IsDeviceUrl(advertisedBase, address))
            baseUri = advertisedBase;

        foreach (var service in document.Descendants().Where(e => e.Name.LocalName == "service"))
        {
            var type = service.Field("serviceType");
            if (type is null || !Upnp.IsTransport(type)) continue;
            var device = service.Ancestors().FirstOrDefault(e => e.Name.LocalName == "device");
            if (device is null || device.Field("deviceType")?.Contains(":MediaServer:", StringComparison.OrdinalIgnoreCase) == true)
                continue;
            var control = service.Field("controlURL");
            if (string.IsNullOrEmpty(control) || !Uri.TryCreate(baseUri, control, out var url)
                || !Upnp.IsDeviceUrl(url, address))
                continue;
            var name = device.Field("friendlyName");
            if (string.IsNullOrWhiteSpace(name)) name = device.Field("modelName");
            if (string.IsNullOrWhiteSpace(name)) name = $"TV at {address}";
            // A TV can also advertise an embedded MediaServer. Only associate
            // services from the same renderer's own service list.
            ReceiverService? manager = null, audio = null;
            foreach (var sibling in service.Parent!.Elements().Where(e => e.Name.LocalName == "service"))
            {
                var serviceType = sibling.Field("serviceType");
                var path = sibling.Field("controlURL");
                if (serviceType is null || string.IsNullOrEmpty(path)
                    || !Uri.TryCreate(baseUri, path, out var endpoint) || !Upnp.IsDeviceUrl(endpoint, address))
                    continue;
                if (Upnp.IsConnectionManager(serviceType)) manager ??= new ReceiverService(endpoint, serviceType);
                else if (Upnp.IsRenderingControl(serviceType) && endpoint.Port > 0 && endpoint.Fragment.Length == 0)
                    audio ??= new ReceiverService(endpoint, serviceType);
                if (manager != null && audio != null) break;
            }
            return new Receiver(name, address, ReceiverKind.Dlna, url, type, manager, audio);
        }
        return null;
    }
}
