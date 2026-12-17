using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using Vesper.Core;
using Vesper.Player;
using Vesper.Server;
using Xunit;

namespace Vesper.Dlna.Tests;

public class RendererTests
{
    private static readonly MediaSource Source = new(new Uri("http://127.0.0.1:8123/video.mp4?a=b&c=d"),
        "🌎 Rock & roll <1>", "video/mp4", 5_000_000_001, new TimeSpan(2, 3, 4));

    [Theory]
    [InlineData("PLAYING", true, 550125, true)]
    [InlineData("PLAYING", false, 550125, false)]
    [InlineData("PLAYING", true, 550000, false)]
    [InlineData("PLAYING", true, 0, false)]
    [InlineData("PAUSED_PLAYBACK", true, 550125, false)]
    [InlineData("STOPPED", true, 550125, false)]
    public async Task RecoveryRequiresOurExactPlayingTrackAndAnUnchangedClock(string state,
        bool matches, int positionMilliseconds, bool expected)
    {
        await using var tv = new FakeTv
        {
            State = state,
            TrackUri = matches ? Source.Url.AbsoluteUri : Source.Url.GetLeftPart(UriPartial.Path)
        };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, default);
        var refresh = Assert.IsAssignableFrom<IPlaybackRecovery>(session);
        Assert.Equal(expected, await refresh.IsStillPlayingAsync(TimeSpan.FromMilliseconds(positionMilliseconds), default));
        Assert.DoesNotContain(tv.Requests, r => r.Name.LocalName == "Seek");
        Assert.Equal(expected, await refresh.TryRefreshAsync(TimeSpan.FromMilliseconds(positionMilliseconds), default));
        var seeks = tv.Requests.Where(r => r.Name.LocalName == "Seek");
        if (expected) Assert.Equal("00:09:10", Assert.Single(seeks).Element("Target")?.Value);
        else Assert.Empty(seeks);
    }

    [Fact]
    public async Task ProgressiveRecoveryOnlyVerifiesTrackAndNeverSeeks()
    {
        var source = new MediaSource(new Uri("http://127.0.0.1:8123/token/video.ts?key=1"), Source.Title,
            "video/mp2ts", IsProgressive: true);
        await using var tv = new FakeTv { TrackUri = source.Url.AbsoluteUri };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, source, default);
        var recovery = Assert.IsAssignableFrom<IPlaybackRecovery>(session);
        var position = TimeSpan.FromMilliseconds(550125);
        Assert.True(await recovery.IsStillPlayingAsync(position, default));
        Assert.False(await recovery.TryRefreshAsync(position, default));
        tv.TrackUri = "http://127.0.0.1:8123/token/video.ts?key=2";
        Assert.False(await recovery.IsStillPlayingAsync(position, default));
        tv.TrackUri = null;
        Assert.False(await recovery.IsStillPlayingAsync(position, default));
        Assert.All(tv.Requests.Skip(2), request =>
            Assert.Contains(request.Name.LocalName, new[] { "GetTransportInfo", "GetPositionInfo" }));
    }

    [Fact]
    public async Task RecoveryRefusesPendingReplacementEvenIfNextReadWouldMatch()
    {
        await using var tv = new FakeTv { TrackUri = "http://127.0.0.1:8123/someone-else.mp4" };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, default);
        var recovery = Assert.IsAssignableFrom<IPlaybackRecovery>(session);
        Assert.Equal(PlaybackState.Buffering, (await session.GetStatusAsync(default)).State);
        tv.TrackUri = Source.Url.AbsoluteUri;
        int requests = tv.Requests.Count;
        Assert.False(await recovery.IsStillPlayingAsync(TimeSpan.FromMilliseconds(550125), default));
        Assert.Equal(requests, tv.Requests.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProgressiveStreamAdvertisesConvertedNonseekableVideoWithoutSize(bool knownDuration)
    {
        var source = new MediaSource(new Uri("http://127.0.0.1:8123/token/video.ts"), Source.Title,
            "video/mp2t", Duration: knownDuration ? Source.Duration : null, IsProgressive: true);
        await using var tv = new FakeTv { TrackUri = source.Url.AbsoluteUri };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, source, CancellationToken.None);
        var command = tv.Requests.First();
        var metadata = XDocument.Parse(command.Element("CurrentURIMetaData")!.Value);
        var resource = metadata.Descendants().Single(e => e.Name.LocalName == "res");
        Assert.Equal(source.Url.AbsoluteUri, resource.Value);
        Assert.Equal(source.Url.AbsoluteUri, command.Element("CurrentURI")?.Value);
        Assert.Null(resource.Attribute("size"));
        Assert.Equal(knownDuration ? "02:03:04" : null, resource.Attribute("duration")?.Value);
        Assert.Equal("http-get:*:video/mp2t:DLNA.ORG_OP=00;DLNA.ORG_CI=1;DLNA.ORG_FLAGS=01700000000000000000000000000000",
            resource.Attribute("protocolInfo")?.Value);
        await Assert.ThrowsAsync<NotSupportedException>(() => session.SeekAsync(TimeSpan.FromSeconds(15), CancellationToken.None));
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Seek");
        Assert.Equal(PlaybackState.Playing, (await session.GetStatusAsync(CancellationToken.None)).State);
        await session.StopAsync(CancellationToken.None);
        Assert.Equal("Stop", tv.Requests.Last().Name.LocalName);
    }

    [Theory]
    [InlineData("video/mp2ts")]
    [InlineData("video/mp2t")]
    public async Task ProgressiveServerHeadersMatchDlnaMetadata(string type)
    {
        var folder = Directory.CreateTempSubdirectory("Vesper-Dlna-");
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "part00000000.ts"), [1, 2]);
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "part00000001.ts"), [3, 4]);
            var video = new SegmentedVideo(folder.FullName, Task.CompletedTask);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var tv = new FakeTv { Sink = $"http-get:*:{type}:*" };
            await tv.StartAsync();
            var provider = new DlnaProvider();
            var selected = await provider.GetTransportStreamTypeAsync(tv.Receiver, timeout.Token);
            await using var server = await MediaServer.StartProgressiveAsync(video, false, IPAddress.Loopback,
                IPAddress.Loopback, timeout.Token, selected);
            var source = new MediaSource(server.Url, Source.Title, server.ContentType, IsProgressive: true);
            await using var session = await provider.PlayAsync(tv.Receiver, source, timeout.Token);
            var command = Assert.Single(tv.Requests, x => x.Name.LocalName == "SetAVTransportURI");
            var metadata = XDocument.Parse(command.Element("CurrentURIMetaData")!.Value);
            var resource = metadata.Descendants().Single(e => e.Name.LocalName == "res");
            Assert.EndsWith(".ts", resource.Value);
            Assert.Equal(server.Url.AbsoluteUri, resource.Value);

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var response = await http.GetAsync(resource.Value, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
            Assert.Null(response.Content.Headers.ContentLength);
            Assert.Contains("none", response.Headers.AcceptRanges);
            var features = response.Headers.GetValues("contentFeatures.dlna.org").Single();
            Assert.Equal($"http-get:*:{response.Content.Headers.ContentType}:{features}", resource.Attribute("protocolInfo")?.Value);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await response.Content.ReadAsByteArrayAsync(timeout.Token));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DifferentTrackEndsSessionAndSuppressesFurtherTvCommands()
    {
        var ct = CancellationToken.None;
        await using var tv = new FakeTv { TrackUri = Source.Url.AbsoluteUri };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, ct);
        Assert.Equal(PlaybackState.Playing, (await session.GetStatusAsync(ct)).State);

        tv.TrackUri = "http://127.0.0.1:8123/other-video.mp4";
        var status = await session.GetStatusAsync(ct);
        Assert.Equal(PlaybackState.Ended, status.State);
        Assert.Null(status.Position);
        var count = tv.Requests.Count;
        await session.StopAsync(ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.PauseAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ResumeAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SeekAsync(TimeSpan.Zero, ct));
        Assert.Equal(status, await session.GetStatusAsync(ct));
        Assert.Equal(count, tv.Requests.Count);
    }

    [Fact]
    public async Task ChangeBetweenPollsIsCaughtBeforeStop()
    {
        var ct = CancellationToken.None;
        await using var tv = new FakeTv { TrackUri = Source.Url.GetLeftPart(UriPartial.Path) };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, ct);
        Assert.Equal(PlaybackState.Playing, (await session.GetStatusAsync(ct)).State);
        tv.TrackUri = "http://127.0.0.1:8124/other-video.mp4";
        await session.StopAsync(ct);
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
        Assert.Equal(PlaybackState.Ended, (await session.GetStatusAsync(ct)).State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstControlChecksForReplacementBeforeInitialPoll(bool stop)
    {
        var ct = CancellationToken.None;
        await using var tv = new FakeTv { TrackUri = "http://127.0.0.1:8123/other-video.mp4" };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, ct);
        if (stop) await session.StopAsync(ct);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => session.PauseAsync(ct));
        Assert.Equal(["SetAVTransportURI", "Play", "GetPositionInfo"], tv.Requests.Select(x => x.Name.LocalName));
        Assert.Equal(PlaybackState.Ended, (await session.GetStatusAsync(ct)).State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("NOT_IMPLEMENTED")]
    [InlineData("video.mp4")]
    [InlineData("dlna-play://opaque-handle")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://127.0.0.1:8123/video.mp4#t=45")]
    public async Task AmbiguousTrackDoesNotEndPlayback(string? value)
    {
        var ct = CancellationToken.None;
        await using var tv = new FakeTv { TrackUri = Source.Url.AbsoluteUri };
        await tv.StartAsync();
        await using var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, ct);
        Assert.Equal(PlaybackState.Playing, (await session.GetStatusAsync(ct)).State);
        tv.TrackUri = value;
        Assert.Equal(PlaybackState.Playing, (await session.GetStatusAsync(ct)).State);
        await session.PauseAsync(ct);
        Assert.Equal("Pause", tv.Requests.Last().Name.LocalName);
    }

    [Fact]
    public async Task StartupWaitsForRepeatedMismatchOnLocalMediaAndIgnoresRedirectedLinks()
    {
        var ct = CancellationToken.None;
        await using var tv = new FakeTv { TrackUri = "http://127.0.0.1:8123/other-video.mp4" };
        await tv.StartAsync();
        var provider = new DlnaProvider();
        await using var local = await provider.PlayAsync(tv.Receiver, Source, ct);
        Assert.Equal(PlaybackState.Buffering, (await local.GetStatusAsync(ct)).State);
        Assert.Equal(PlaybackState.Ended, (await local.GetStatusAsync(ct)).State);
        await using var link = await provider.PlayAsync(tv.Receiver, Source with { Length = null }, ct);
        Assert.Equal(PlaybackState.Playing, (await link.GetStatusAsync(ct)).State);
        Assert.Equal(PlaybackState.Playing, (await link.GetStatusAsync(ct)).State);
    }

    [Theory]
    [InlineData("mp4", "video/mp4")]
    [InlineData("ts", "video/mp2ts")]
    public async Task ReceiverReadsOriginalBytesFromAdvertisedDlnaUrl(string extension, string expectedType)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N} & friends.{extension}");
        try
        {
            var bytes = new byte[400_000];
            Random.Shared.NextBytes(bytes);
            await File.WriteAllBytesAsync(path, bytes);
            await using var tv = new FakeTv { Sink = "http-get:*:video/mp2ts:*" };
            await tv.StartAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var playback = await Playback.StartAsync(new DlnaProvider(), tv.Receiver,
                Video.Open(path), PlaybackMode.Direct, new Progress<string>(), timeout.Token);

            Assert.Equal(extension == "ts" ? 1 : 0, tv.Requests.Count(x => x.Name.LocalName == "GetProtocolInfo"));
            var command = Assert.Single(tv.Requests, x => x.Name.LocalName == "SetAVTransportURI");
            var uri = new Uri(command.Element("CurrentURI")!.Value);
            Assert.True(uri.IsLoopback);
            Assert.DoesNotContain(Path.GetFileName(path), uri.AbsolutePath);
            var metadata = XDocument.Parse(command.Element("CurrentURIMetaData")!.Value);
            var resource = metadata.Descendants().Single(e => e.Name.LocalName == "res");
            Assert.Equal(uri.AbsoluteUri, resource.Value);

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Add("getcontentFeatures.dlna.org", "1");
            request.Headers.Range = new RangeHeaderValue(100_000, 355_555);
            using var response = await http.SendAsync(request, timeout.Token);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal(expectedType, response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.ConnectionClose);
            Assert.Equal("Streaming", response.Headers.GetValues("transferMode.dlna.org").Single());
            var features = response.Headers.GetValues("contentFeatures.dlna.org").Single();
            Assert.Equal($"http-get:*:{response.Content.Headers.ContentType}:{features}", resource.Attribute("protocolInfo")?.Value);
            Assert.Equal(bytes[100_000..355_556], await response.Content.ReadAsByteArrayAsync(timeout.Token));
            Assert.Equal(255_556L, playback.BytesSent);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadsHisenseRendererFromAlternatePortAndHandlesMissingTrailingSlash()
    {
        var host = IPAddress.Parse("192.168.1.30");
        var packet = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n" +
            "Location: http://192.168.1.30:18400/MediaServer/rendererdevicedesc.xml\r\n\r\n");
        var uri = Ssdp.Location(packet, host);
        Assert.NotNull(uri);
        var doc = XDocument.Parse("""
            <root>
                <device>
                    <deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType>
                    <friendlyName>Living Room TV</friendlyName>
                    <serviceList><service>
                        <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
                        <controlURL>/upnp/control/mingusavtr</controlURL>
                    </service></serviceList>
                </device>
                <URLBase>http://192.168.1.30:18400</URLBase>
            </root>
            """);
        var tv = Ssdp.ReadRenderer(doc, uri, host);
        Assert.Equal("Living Room TV", tv?.Name);
        Assert.Equal("http://192.168.1.30:18400/upnp/control/mingusavtr", tv?.Endpoint.AbsoluteUri);
    }

    [Fact]
    public async Task DiscoveryThroughPlaybackAndControl()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        await using var tv = new FakeTv();
        await tv.StartAsync();
        using var responder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)responder.Client.LocalEndPoint!;
        var discovery = Ssdp.FindAsync(endpoint, ct);
        var mSearch = await responder.ReceiveAsync(ct);
        var message = Encoding.ASCII.GetString(mSearch.Buffer);
        Assert.StartsWith($"M-SEARCH * HTTP/1.1\r\nHOST: {endpoint}\r\n", message);
        Assert.Contains("MAN: \"ssdp:discover\"\r\n", message);
        Assert.Contains("ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n", message);
        Assert.EndsWith("\r\n\r\n", message);
        var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nLocation: {tv.Description}\r\n\r\n");
        await responder.SendAsync(reply, mSearch.RemoteEndPoint, ct);
        await responder.SendAsync(reply, mSearch.RemoteEndPoint, ct);
        var receiver = await discovery;
        Assert.Equal(tv.Receiver, receiver);
        Assert.Equal(1, tv.Gets);

        await using var session = await new DlnaProvider().PlayAsync(receiver!, Source, ct);
        var command = tv.Requests.First();
        Assert.Equal(Source.Url.AbsoluteUri, command.Element("CurrentURI")?.Value);
        var metadata = XDocument.Parse(command.Element("CurrentURIMetaData")!.Value);
        var item = metadata.Root!.Elements().Single();
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        Assert.Equal(Source.Title, item.Element(dc + "title")?.Value);
        var resource = item.Element(item.Name.Namespace + "res")!;
        Assert.Equal(Source.Url.AbsoluteUri, resource.Value);
        Assert.StartsWith("http-get:*:video/mp4:DLNA.ORG_OP=01;", resource.Attribute("protocolInfo")!.Value);
        Assert.Equal("5000000001", resource.Attribute("size")?.Value);
        Assert.Equal("02:03:04", resource.Attribute("duration")?.Value);
        Assert.Equal("1", tv.Requests.Last().Element("Speed")?.Value);
        await session.PauseAsync(ct);
        tv.State = "PAUSED_PLAYBACK";
        var status = await session.GetStatusAsync(ct);
        Assert.Equal(PlaybackState.Paused, status.State);
        Assert.Equal(TimeSpan.FromSeconds(550.125), status.Position);
        Assert.Equal(Source.Duration, status.Duration);
        await session.SeekAsync(TimeSpan.FromHours(25), ct);
        Assert.Equal("25:00:00", tv.Requests.Last().Element("Target")?.Value);
        await session.ResumeAsync(ct);
        await session.StopAsync(ct);
        Assert.Equal(["SetAVTransportURI", "Play", "GetPositionInfo", "Pause", "GetTransportInfo", "GetPositionInfo", "Seek", "Play", "Stop"],
            tv.Requests.Select(x => x.Name.LocalName));
    }

    [Fact]
    public async Task RecoversFromRendererQuirksAndDisposesWithoutStopping()
    {
        var ct = CancellationToken.None;
        await using var tv = new FakeTv { CurrentUri = Source.Url.AbsoluteUri };
        await tv.StartAsync();
        int sets = 0;
        tv.ErrorCode = x => x.Name.LocalName switch
        {
            "SetAVTransportURI" => ++sets == 1 ? 714 : 0,
            "Play" => 701, // already playing
            "Seek" when x.Element("Unit")?.Value == "REL_TIME" => 710,
            "GetPositionInfo" => 401, // unsupported
            _ => 0
        };
        var session = await new DlnaProvider().PlayAsync(tv.Receiver, Source, ct);
        Assert.Equal(["SetAVTransportURI", "SetAVTransportURI", "Play", "GetTransportInfo", "GetPositionInfo", "GetMediaInfo"],
            tv.Requests.Select(x => x.Name.LocalName));
        Assert.Equal("", tv.Requests.ElementAt(1).Element("CurrentURIMetaData")?.Value);
        await session.SeekAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal("ABS_TIME", tv.Requests.Last().Element("Unit")?.Value);
        Assert.Equal(new PlaybackStatus(PlaybackState.Playing), await session.GetStatusAsync(ct));
        Assert.Equal(new PlaybackStatus(PlaybackState.Playing), await session.GetStatusAsync(ct));
        Assert.Single(tv.Requests, x => x.Name.LocalName == "GetPositionInfo");
        await session.DisposeAsync();
        Assert.DoesNotContain(tv.Requests, x => x.Name.LocalName == "Stop");
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.StopAsync(ct));
    }

    [Fact]
    public async Task FailuresDoNotStartPlayback()
    {
        await using var tv = new FakeTv();
        await tv.StartAsync();
        tv.ErrorCode = _ => 714;
        var provider = new DlnaProvider();
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            provider.PlayAsync(tv.Receiver, Source, CancellationToken.None));
        Assert.Contains("714", error.Message);
        Assert.Equal(["SetAVTransportURI", "SetAVTransportURI"], tv.Requests.Select(x => x.Name.LocalName));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.FindAsync(IPAddress.Loopback, new CancellationToken(true)));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.PlayAsync(
            tv.Receiver with { Address = IPAddress.Parse("192.168.1.1") }, Source, CancellationToken.None));
    }

    [Theory]
    [InlineData("http://other.example/")]
    [InlineData("file:///C:/test.xml")]
    [InlineData("http://127.0.0.1@192.168.0.1/test.xml")]
    [InlineData("http://admin@127.0.0.1/test.xml")]
    public void IgnoresUntrustedDiscoveryAndControlUrls(string url)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nLOCATION: {url}\r\n\r\n");
        Assert.Null(Ssdp.Location(bytes, IPAddress.Loopback));
        var doc = XDocument.Parse($"""
            <root><device><serviceList><service>
             <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
             <controlURL>{url}</controlURL></service></serviceList></device></root>
            """);
        Assert.Null(Ssdp.ReadRenderer(doc, new Uri("http://127.0.0.1/tv.xml"), IPAddress.Loopback));
    }

    [Theory]
    [InlineData("NOT_IMPLEMENTED")]
    [InlineData("00:60:00")]
    [InlineData("0:0:NaN")]
    [InlineData("1234567890:12:34")]
    [InlineData("-1:10:59")]
    public void RejectsUnsupportedOrMalformedTimes(string clock) => Assert.Null(DlnaSession.ParseClock(clock));

    [Fact]
    public void ReadsNestedRendererWithRelativePathAndIgnoresMediaServer()
    {
        var xml = XDocument.Parse("""
            <root><device>
              <deviceType>urn:schemas-upnp-org:device:MediaServer:1</deviceType>
              <serviceList><service>
                <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
                <controlURL>/server</controlURL>
              </service></serviceList>
              <deviceList><device>
                <deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType>
                <modelName>Hisense TV</modelName>
                <serviceList><service>
                  <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
                  <controlURL>control</controlURL>
                </service></serviceList>
              </device></deviceList>
            </device></root>
            """);
        var renderer = Ssdp.ReadRenderer(xml, new Uri("http://127.0.0.1:3210/api/tv.xml"), IPAddress.Loopback);
        Assert.Equal("Hisense TV", renderer?.Name);
        Assert.Equal("http://127.0.0.1:3210/api/control", renderer?.Endpoint.AbsoluteUri);
    }
}
