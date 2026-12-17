using System.Collections.Concurrent;
using System.Net;
using System.Xml.Linq;
using Vesper.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Vesper.Dlna.Tests;

internal sealed class FakeTv : IAsyncDisposable
{
    private const string Service = "urn:schemas-upnp-org:service:AVTransport:2";
    private const string Manager = "urn:schemas-upnp-org:service:ConnectionManager:3";
    internal const string Audio = "urn:schemas-upnp-org:service:RenderingControl:2";
    private readonly WebApplication _app;
    internal Uri Description => new(new Uri(_app.Urls.Single()), "upnp/tv.xml");
    internal Receiver Receiver => new("TV & sound", IPAddress.Loopback, ReceiverKind.Dlna,
        new Uri(Description, "/svc/control"), Service, new ReceiverService(new Uri(Description, "/svc/protocols"), Manager),
        new ReceiverService(new Uri(Description, "/svc/audio"), Audio));
    internal ConcurrentQueue<XElement> Requests { get; } = new();
    internal int Gets => _gets;
    private int _gets;
    internal Func<XElement, int> ErrorCode { get; set; } = _ => 0;
    internal Func<string, bool> DropReply { get; set; } = _ => false;
    internal Func<string, bool> StallReply { get; set; } = _ => false;
    internal string State { get; set; } = "PLAYING";
    internal string? TrackUri { get; set; }
    internal string? CurrentUri { get; set; }
    internal string? Sink { get; set; }
    internal string Volume { get; set; } = "23";
    internal string Mute { get; set; } = "0";
    internal string? AudioReply { get; set; }

    internal FakeTv()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        _app = builder.Build();
        _app.MapGet("/upnp/tv.xml", () =>
        {
            Interlocked.Increment(ref _gets);
            return Results.Content($"""
                <root xmlns="urn:schemas-upnp-org:device-1-0">
                  <URLBase>{new Uri(Description, "/svc/")}</URLBase>
                  <device>
                    <deviceType>urn:schemas-upnp-org:device:MediaRenderer:2</deviceType>
                    <friendlyName>TV &amp; sound</friendlyName>
                    <serviceList>
                      <service>
                        <serviceType>{Service}</serviceType>
                        <controlURL>control</controlURL>
                      </service>
                      <service>
                        <serviceType>{Manager}</serviceType>
                        <controlURL>protocols</controlURL>
                      </service>
                      <service>
                        <serviceType>{Audio}</serviceType>
                        <controlURL>audio</controlURL>
                      </service>
                    </serviceList>
                  </device>
                </root>
                """, "text/xml");
        });
        _app.MapPost("/svc/control", (HttpRequest request) => ReplyAsync(request));
        _app.MapPost("/svc/protocols", (HttpRequest request) => ReplyAsync(request));
        _app.MapPost("/svc/audio", (HttpRequest request) => ReplyAsync(request));
    }

    private async Task<IResult> ReplyAsync(HttpRequest request)
    {
        var envelope = await XDocument.LoadAsync(request.Body, LoadOptions.None, request.HttpContext.RequestAborted);
        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        var payload = envelope.Root!.Element(soap + "Body")!.Elements().Single();
        var action = payload.Name.LocalName;
        var manager = request.Path == "/svc/protocols";
        var audio = request.Path == "/svc/audio";
        var service = audio ? Audio : manager ? Manager : Service;
        if (payload.Name.NamespaceName != service
            || (manager ? action != "GetProtocolInfo" || payload.HasElements : payload.Element("InstanceID")?.Value != "0")
            || (audio && payload.Element("Channel")?.Value != "Master")
            || request.Headers["SOAPACTION"] != $"\"{service}#{action}\""
            || request.ContentType?.StartsWith("text/xml") != true)
            return Results.BadRequest();

        Requests.Enqueue(payload);
        int error = ErrorCode(payload);
        if (audio && error == 0)
        {
            if (action == "SetVolume") Volume = payload.Element("DesiredVolume")!.Value;
            if (action == "SetMute") Mute = payload.Element("DesiredMute")!.Value;
        }
        if (DropReply(action))
        {
            request.HttpContext.Abort();
            return Results.Empty;
        }
        if (StallReply(action))
            await Task.Delay(Timeout.Infinite, request.HttpContext.RequestAborted);
        string fields = action switch
        {
            "GetTransportInfo" => $"<CurrentTransportState>{State}</CurrentTransportState><CurrentTransportStatus>OK</CurrentTransportStatus>",
            "GetPositionInfo" => "<RelTime>00:09:10.125</RelTime><TrackDuration>02:03:04</TrackDuration>"
                + (TrackUri is { } uri ? new XElement("TrackURI", uri).ToString() : ""),
            "GetMediaInfo" => new XElement("CurrentURI", CurrentUri).ToString(),
            "GetProtocolInfo" => "<Source>http-get:*:video/mp2ts:*</Source>" + new XElement("Sink", Sink),
            "GetVolume" => new XElement("CurrentVolume", Volume).ToString(),
            "GetMute" => new XElement("CurrentMute", Mute).ToString(),
            _ => ""
        };
        string body = error != 0
            ? $"""
               <s:Fault><detail><UPnPError xmlns="urn:schemas-upnp-org:control-1-0">
                 <errorCode>{error}</errorCode><errorDescription>Rejected</errorDescription>
               </UPnPError></detail></s:Fault>
               """
            : $"""<u:{action}Response xmlns:u="{service}">{fields}</u:{action}Response>""";
        if (audio && AudioReply != null) body = AudioReply;
        return Results.Content($"""<s:Envelope xmlns:s="{soap}"><s:Body>{body}</s:Body></s:Envelope>""",
            "text/xml", statusCode: error != 0 ? 500 : 200);
    }

    internal Task StartAsync() => _app.StartAsync();
    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
