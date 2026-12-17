using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Vesper.Core;

namespace Vesper.Dlna;

public sealed class DlnaProvider : IReceiverProvider, ITransportStreamProvider
{
    private const string StandardTs = "video/mp2t";
    private const string VidaaTs = "video/mp2ts";

    public ReceiverKind Kind => ReceiverKind.Dlna;

    public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) =>
        Ssdp.DiscoverAsync(found, ct);

    public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) =>
        address.AddressFamily == AddressFamily.InterNetwork
            ? Ssdp.FindAsync(new IPEndPoint(address, 1900), ct)
            : Task.FromResult<Receiver?>(null);

    public async Task<string> GetTransportStreamTypeAsync(Receiver receiver, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (receiver.Kind != Kind || !Upnp.IsDeviceUrl(receiver.Endpoint, receiver.Address)
            || receiver.ServiceType is { } transport && !Upnp.IsTransport(transport))
            return StandardTs;

        // Some VIDAA receivers advertise only this alternate spelling. A saved
        // receiver may predate discovery of its optional ConnectionManager.
        var fallback = receiver.Endpoint.AbsolutePath.Equals("/upnp/control/mingusavtr", StringComparison.OrdinalIgnoreCase)
            ? VidaaTs : StandardTs;
        if (receiver.ConnectionManager is not { } manager || !Upnp.IsConnectionManager(manager.ServiceType)
            || !Upnp.IsDeviceUrl(manager.Endpoint, receiver.Address))
            return fallback;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            // GetProtocolInfo has no InstanceID or other input arguments.
            using var request = Upnp.SoapRequest(manager.Endpoint, manager.ServiceType, "GetProtocolInfo");
            using var response = await Upnp.Http.SendAsync(request, limit.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var sink = Upnp.ReadXml(stream).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "GetProtocolInfoResponse")?.Field("Sink");
            ct.ThrowIfCancellationRequested();
            return AdvertisedType(sink) ?? fallback;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or XmlException)
        {
            ct.ThrowIfCancellationRequested();
            return fallback;
        }
    }

    private static string? AdvertisedType(string? sink)
    {
        if (string.IsNullOrWhiteSpace(sink)) return null;
        bool supportsAlternate = false;
        foreach (var protocol in sink.Split(','))
        {
            var fields = protocol.Split(':', 4, StringSplitOptions.TrimEntries);
            if (fields.Length != 4 || !fields[0].Equals("http-get", StringComparison.OrdinalIgnoreCase)) continue;
            if (fields[2].Equals(StandardTs, StringComparison.OrdinalIgnoreCase)) return StandardTs;
            if (fields[2].Equals(VidaaTs, StringComparison.OrdinalIgnoreCase)) supportsAlternate = true;
        }
        return supportsAlternate ? VidaaTs : null;
    }

    public async Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct)
    {
        if (receiver.Kind != Kind || !Upnp.IsDeviceUrl(receiver.Endpoint, receiver.Address)
            || receiver.ServiceType is { } type && !Upnp.IsTransport(type))
            throw new ArgumentException("Expected a DLNA renderer and its AVTransport address.", nameof(receiver));

        var session = new DlnaSession(receiver, source);
        await session.StartAsync(ct).ConfigureAwait(false);
        return session;
    }
}

internal static class Upnp
{
    internal const string Transport = "urn:schemas-upnp-org:service:AVTransport:";
    private const string ConnectionManager = "urn:schemas-upnp-org:service:ConnectionManager:";
    private const string RenderingControl = "urn:schemas-upnp-org:service:RenderingControl:";

    // Both the description and control endpoints come from untrusted LAN traffic.
    // Don't follow redirects, resolve hostnames, forward credentials, or use a web proxy.
    internal static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = ConnectAsync,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30)
    })
    {
        Timeout = TimeSpan.FromSeconds(6),
        MaxResponseContentBufferSize = 512 * 1024
    };

    // Let a slow first handshake finish while giving a lost SYN a second chance.
    // Both attempts share the handler's five-second connect budget. Only the
    // selected socket receives an HTTP request, even when both connect at once.
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var target = new IPEndPoint(IPAddress.Parse(context.DnsEndPoint.Host), context.DnsEndPoint.Port);
        using var attempts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = TryConnectAsync(target, 0, attempts.Token);
        var second = TryConnectAsync(target, Random.Shared.Next(650, 1050), attempts.Token);
        var completed = await Task.WhenAny(first, second).ConfigureAwait(false);
        var other = completed == first ? second : first;
        var connected = await completed.ConfigureAwait(false);
        if (connected is null) connected = await other.ConfigureAwait(false);
        else
        {
            attempts.Cancel();
            (await other.ConfigureAwait(false))?.Dispose();
        }
        if (ct.IsCancellationRequested)
        {
            connected?.Dispose();
            ct.ThrowIfCancellationRequested();
        }
        if (connected is null) throw new SocketException((int)SocketError.NotConnected);
        return new NetworkStream(connected, ownsSocket: true);
    }

    private static async Task<Socket?> TryConnectAsync(IPEndPoint target, int delay, CancellationToken ct)
    {
        Socket? socket = null;
        try
        {
            if (delay != 0) await Task.Delay(delay, ct).ConfigureAwait(false);
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(target, ct).ConfigureAwait(false);
            return socket;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            socket?.Dispose();
            return null;
        }
    }

    internal static bool IsDeviceUrl(Uri url, IPAddress address) =>
        url.IsAbsoluteUri && url.Scheme is "http" or "https" && url.UserInfo.Length == 0
        && url.HostNameType == UriHostNameType.IPv4 && url.Host == address.ToString();

    internal static bool IsTransport(string type) => IsService(type, Transport);
    internal static bool IsConnectionManager(string type) => IsService(type, ConnectionManager);
    internal static bool IsRenderingControl(string type) => IsService(type, RenderingControl);

    private static bool IsService(string type, string prefix) =>
        type.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && type.Length == prefix.Length + 1 && type[^1] is >= '1' and <= '9';

    internal static HttpRequestMessage SoapRequest(Uri endpoint, string type, string action, params XElement[] args)
    {
        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        XNamespace service = type;
        var envelope = new XElement(soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", soap),
            new XAttribute(soap + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(soap + "Body",
                new XElement(service + action, new XAttribute(XNamespace.Xmlns + "u", service), args)));
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Add("SOAPACTION", $"\"{type}#{action}\"");
        request.Content = new StringContent("<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml");
        return request;
    }

    internal static XDocument ReadXml(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 512 * 1024
        });
        return XDocument.Load(reader);
    }

    internal static string? Field(this XContainer parent, string name) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
}
