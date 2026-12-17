using System.Net;
using System.Xml.Linq;
using Vesper.Core;
using Xunit;

namespace Vesper.Dlna.Tests;

public sealed class ProtocolInfoTests
{
    private readonly ITransportStreamProvider _provider = new DlnaProvider();
    private const string VidaaPath = "/upnp/control/mingusavtr";

    [Theory]
    [InlineData("http-get:*:video/mp2ts:*", "video/mp2ts")]
    [InlineData("http-get:*:video/mp4:*, HTTP-GET:*:VIDEO/MP2TS:DLNA.ORG_OP=00", "video/mp2ts")]
    [InlineData("http-get:*:video/mp2ts:*,\r\nhttp-get:*:video/mp2t:*", "video/mp2t")]
    [InlineData("http-get:*:video/mp2t:*,http-get:*:video/mp2ts:*", "video/mp2t")]
    [InlineData("rtsp-rtp-udp:*:video/mp2ts:*,http-get:*:video/mp2ts-other:*", "video/mp2t")]
    [InlineData("http-get:*:video/mpeg:*,http-get:*:*:*", "video/mp2t")]
    [InlineData(null, "video/mp2t")]
    public async Task NegotiatesOnlyHttpSinkTypesFromAdvertisedService(string? sink, string expected)
    {
        await using var tv = new FakeTv { Sink = sink };
        await tv.StartAsync();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var descriptor = XDocument.Parse(await http.GetStringAsync(tv.Description));
        var receiver = Ssdp.ReadRenderer(descriptor, tv.Description, IPAddress.Loopback);
        Assert.Equal(tv.Receiver, receiver);
        Assert.Empty(tv.Requests);
        Assert.Equal(expected, await _provider.GetTransportStreamTypeAsync(receiver!, default));
        Assert.Equal("GetProtocolInfo", Assert.Single(tv.Requests).Name.LocalName);
    }

    [Fact]
    public async Task ExplicitStandardMimeOverridesVidaaFallbackAndFaultsUseTheFallback()
    {
        await using var tv = new FakeTv { Sink = "http-get:*:video/mp2t:*" };
        await tv.StartAsync();
        var receiver = tv.Receiver with { Endpoint = new Uri(tv.Description, VidaaPath) };
        Assert.Equal("video/mp2t", await _provider.GetTransportStreamTypeAsync(receiver, default));
        tv.ErrorCode = _ => 401;
        Assert.Equal("video/mp2ts", await _provider.GetTransportStreamTypeAsync(receiver, default));
        Assert.Equal("video/mp2t", await _provider.GetTransportStreamTypeAsync(tv.Receiver, default));
    }

    [Theory]
    [InlineData(VidaaPath, "video/mp2ts")]
    [InlineData("/upnp/control/mingusavtr-other", "video/mp2t")]
    [InlineData("/other/upnp/control/mingusavtr", "video/mp2t")]
    public async Task MissingOrUntrustedServicesDoNotTriggerRequests(string path, string expected)
    {
        await using var tv = new FakeTv();
        await tv.StartAsync();
        var receiver = tv.Receiver with { Endpoint = new Uri(tv.Description, path), ConnectionManager = null };
        Assert.Equal(expected, await _provider.GetTransportStreamTypeAsync(receiver, default));
        var badType = tv.Receiver.ConnectionManager! with { ServiceType = "urn:schemas-upnp-org:service:AVTransport:1" };
        Assert.Equal(expected, await _provider.GetTransportStreamTypeAsync(receiver with { ConnectionManager = badType }, default));
        var badHost = tv.Receiver.ConnectionManager! with { Endpoint = new Uri("http://127.0.0.2/svc/protocols") };
        Assert.Equal(expected, await _provider.GetTransportStreamTypeAsync(receiver with { ConnectionManager = badHost }, default));
        Assert.Empty(tv.Requests);
    }

    [Fact]
    public void IgnoresServiceOnDifferentDeviceOrAddress()
    {
        var descriptor = XDocument.Parse("""
            <root><device>
              <serviceList><service>
                <serviceType>urn:schemas-upnp-org:service:ConnectionManager:1</serviceType>
                <controlURL>/wrong-device</controlURL>
              </service></serviceList>
              <deviceList><device><serviceList>
                <service>
                  <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
                  <controlURL>/control</controlURL>
                </service>
                <service>
                  <serviceType>urn:schemas-upnp-org:service:ConnectionManager:1</serviceType>
                  <controlURL>http://127.0.0.2/wrong-address</controlURL>
                </service>
              </serviceList></device></deviceList>
            </device></root>
            """);
        var receiver = Ssdp.ReadRenderer(descriptor, new Uri("http://127.0.0.1/description.xml"), IPAddress.Loopback);
        Assert.NotNull(receiver);
        Assert.Null(receiver.ConnectionManager);
    }

    [Fact]
    public async Task CallerCancellationIsNotSilentlyConvertedToFallback()
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tv = new FakeTv { StallReply = _ => received.TrySetResult() };
        await tv.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var query = _provider.GetTransportStreamTypeAsync(tv.Receiver, limit.Token);
        await received.Task.WaitAsync(limit.Token);
        limit.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query);
    }

    [Fact]
    public async Task UnresponsiveServiceFallsBackWithinStartupBudget()
    {
        await using var tv = new FakeTv { StallReply = _ => true };
        await tv.StartAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var receiver = tv.Receiver with { Endpoint = new Uri(tv.Description, VidaaPath) };
        Assert.Equal("video/mp2ts", await _provider.GetTransportStreamTypeAsync(receiver, limit.Token));
        Assert.Single(tv.Requests);
    }
}
