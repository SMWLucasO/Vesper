using System.Net;
using System.Xml.Linq;
using Vesper.Core;
using Xunit;

namespace Vesper.Dlna.Tests;

public sealed class TvAudioTests
{
    [Fact]
    public async Task DiscoversAndControlsTheAdvertisedMasterChannel()
    {
        await using var tv = new FakeTv();
        await tv.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var descriptor = XDocument.Parse(await client.GetStringAsync(tv.Description));
        var receiver = Ssdp.ReadRenderer(descriptor, tv.Description, IPAddress.Loopback);
        Assert.NotNull(receiver);
        Assert.Equal(tv.Receiver, receiver);
        Assert.True(TvAudio.IsSupported(receiver));
        Assert.Empty(tv.Requests);
        Assert.Equal(23, await TvAudio.GetVolumeAsync(receiver, default));
        Assert.False(await TvAudio.GetMuteAsync(receiver, default));
        foreach (var volume in new[] { 0, 100, 37 })
        {
            await TvAudio.SetVolumeAsync(receiver, volume, default);
            Assert.Equal(volume, await TvAudio.GetVolumeAsync(receiver, default));
        }
        foreach (bool mute in new[] { true, false })
        {
            await TvAudio.SetMuteAsync(receiver, mute, default);
            Assert.Equal(mute ? "1" : "0", tv.Mute);
            Assert.Equal(mute, await TvAudio.GetMuteAsync(receiver, default));
        }
        Assert.Equal(12, tv.Requests.Count);
        Assert.All(tv.Requests, request =>
        {
            Assert.Equal(FakeTv.Audio, request.Name.NamespaceName);
            var args = request.Elements().Select(e => e.Name.LocalName).ToArray();
            string[] expected = request.Name.LocalName switch
            {
                "SetVolume" => ["InstanceID", "Channel", "DesiredVolume"],
                "SetMute" => ["InstanceID", "Channel", "DesiredMute"],
                _ => ["InstanceID", "Channel"]
            };
            Assert.Equal(expected, args);
        });
    }

    [Fact]
    public void DiscoveryRejectsUnrelatedDeviceAndUnsafeOrMalformedServices()
    {
        var xml = XDocument.Parse($"""
            <root><device>
              <serviceList><service><serviceType>{FakeTv.Audio}</serviceType><controlURL>/wrong-device</controlURL></service></serviceList>
              <deviceList><device><serviceList>
                <service><serviceType>{FakeTv.Audio}</serviceType><controlURL>http://127.0.0.2/other</controlURL></service>
                <service><serviceType>{FakeTv.Audio}x</serviceType><controlURL>/invalid</controlURL></service>
                <service><serviceType>{FakeTv.Audio}</serviceType><controlURL>http://user@127.0.0.1/secret</controlURL></service>
                <service><serviceType>{Upnp.Transport}1</serviceType><controlURL>/control</controlURL></service>
              </serviceList></device></deviceList>
            </device></root>
            """);
        var receiver = Ssdp.ReadRenderer(xml, new Uri("http://127.0.0.1/tv.xml"), IPAddress.Loopback);
        Assert.NotNull(receiver);
        Assert.Null(receiver.RenderingControl);
        Assert.False(TvAudio.IsSupported(receiver));
    }

    [Fact]
    public async Task RechecksSavedServicesAndRejectsBadVolumeBeforeSending()
    {
        await using var tv = new FakeTv();
        await tv.StartAsync();
        var receiver = tv.Receiver;
        var service = receiver.RenderingControl!;
        foreach (var unsupported in new[]
        {
            receiver with { Kind = ReceiverKind.Cast },
            receiver with { Endpoint = new Uri("http://127.0.0.2/control") },
            receiver with { ServiceType = FakeTv.Audio },
            receiver with { RenderingControl = null },
            receiver with { RenderingControl = receiver.ConnectionManager },
            receiver with { RenderingControl = service with { ServiceType = FakeTv.Audio + "\r\nInjected: foo" } },
            receiver with { RenderingControl = service with { Endpoint = new Uri("http://127.0.0.2/control") } },
            receiver with { RenderingControl = service with { Endpoint = new Uri("http://name@127.0.0.1/control") } },
            receiver with { RenderingControl = service with { Endpoint = new Uri("http://localhost/control") } },
            receiver with { RenderingControl = service with { Endpoint = new Uri("/relative", UriKind.Relative) } }
        })
        {
            Assert.False(TvAudio.IsSupported(unsupported));
            await Assert.ThrowsAsync<NotSupportedException>(() => TvAudio.SetMuteAsync(unsupported, true, default));
        }
        foreach (int volume in new[] { -1, 101, int.MaxValue })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => TvAudio.SetVolumeAsync(receiver, volume, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TvAudio.SetMuteAsync(receiver, true, new(true)));
        Assert.Empty(tv.Requests);
    }

    [Fact]
    public async Task ParsesUpnpBooleansAndRefusesInvalidValues()
    {
        await using var tv = new FakeTv();
        await tv.StartAsync();
        foreach (var (value, expected) in new[] { (" True ", true), ("FALSE", false), ("yes", true), ("no", false) })
        {
            tv.Mute = value;
            Assert.Equal(expected, await TvAudio.GetMuteAsync(tv.Receiver, default));
        }
        tv.Mute = "unknown";
        await Assert.ThrowsAsync<InvalidDataException>(() => TvAudio.GetMuteAsync(tv.Receiver, default));
        foreach (string value in new[] { "", "-1", "101", "1.5", "1e2", "50%" })
        {
            tv.Volume = value;
            await Assert.ThrowsAsync<InvalidDataException>(() => TvAudio.GetVolumeAsync(tv.Receiver, default));
        }
    }

    [Fact]
    public async Task RejectsWrongOrAmbiguousSoapRepliesAndReportsFaults()
    {
        await using var tv = new FakeTv();
        await tv.StartAsync();
        foreach (string body in new[]
        {
            "", "<broken", "<GetVolumeResponse><CurrentVolume>32</CurrentVolume></GetVolumeResponse>",
            $"<GetMuteResponse xmlns='{FakeTv.Audio}'><CurrentVolume>32</CurrentVolume></GetMuteResponse>",
            $"<GetVolumeResponse xmlns='{FakeTv.Audio}'><CurrentVolume>1</CurrentVolume><CurrentVolume>2</CurrentVolume></GetVolumeResponse>",
            $"<GetVolumeResponse xmlns='{FakeTv.Audio}'><CurrentVolume><nested>2</nested></CurrentVolume></GetVolumeResponse>"
        })
        {
            tv.AudioReply = body;
            await Assert.ThrowsAsync<InvalidDataException>(() => TvAudio.GetVolumeAsync(tv.Receiver, default));
        }
        tv.AudioReply = "<s:Fault><detail><UPnPError><errorCode>401</errorCode></UPnPError></detail></s:Fault>";
        var successFault = await Assert.ThrowsAsync<InvalidOperationException>(() => TvAudio.SetVolumeAsync(tv.Receiver, 12, default));
        Assert.Contains("401", successFault.Message);
        tv.AudioReply = null;
        tv.ErrorCode = _ => 402;
        var serverFault = await Assert.ThrowsAsync<InvalidOperationException>(() => TvAudio.SetMuteAsync(tv.Receiver, true, default));
        Assert.Contains("402", serverFault.Message);
    }

    [Fact]
    public async Task LostSetterReplyNeverReplaysTheChange()
    {
        await using var tv = new FakeTv { DropReply = _ => true };
        await tv.StartAsync();
        await Assert.ThrowsAsync<HttpRequestException>(() => TvAudio.SetVolumeAsync(tv.Receiver, 17, default));
        Assert.Equal("17", tv.Volume);
        Assert.Equal("SetVolume", Assert.Single(tv.Requests).Name.LocalName);
    }

    [Fact]
    public async Task DistinguishesCallerCancellationFromAnUnresponsiveReceiver()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tv = new FakeTv { StallReply = _ => { started.TrySetResult(); return true; } };
        await tv.StartAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var stop = new CancellationTokenSource();
        var pending = TvAudio.GetVolumeAsync(tv.Receiver, stop.Token);
        await started.Task.WaitAsync(deadline.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<TimeoutException>(() => TvAudio.SetMuteAsync(tv.Receiver, true, deadline.Token));
        Assert.Equal(2, tv.Requests.Count);
    }
}
