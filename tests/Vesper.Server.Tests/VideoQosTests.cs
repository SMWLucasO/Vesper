using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Xunit.Abstractions;

namespace Vesper.Server.Tests;

public sealed class VideoQosTests(ITestOutputHelper output)
{
    [Fact]
    public async Task OnlyAuthorizedMediaGetsStartVideoFlowsAndPlaybackSurvivesRefusal()
    {
        var path = Path.GetTempFileName();
        try
        {
            byte[] content = [1, 2, 3, 4, 5];
            await File.WriteAllBytesAsync(path, content);
            await using var server = await MediaServer.StartAsync(path, "video/mp4",
                IPAddress.Loopback, IPAddress.Loopback);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var head = await client.SendAsync(new(HttpMethod.Head, server.Url));
            using var denied = await client.GetAsync(new Uri(server.Url, "/other"));
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.Null(server.InspectTransfer());

            Assert.Equal(content, await client.GetByteArrayAsync(server.Url));
            var first = Assert.IsType<MediaTransfer>(server.InspectTransfer());
            if (OperatingSystem.IsWindows() && File.Exists(Path.Combine(Environment.SystemDirectory, "qwave.dll")))
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (first.VideoQosResult is null)
                {
                    await Task.Delay(20, limit.Token);
                    first = Assert.IsType<MediaTransfer>(server.InspectTransfer());
                }
                // A service or policy can reject loopback traffic. Keep streaming on the same connection.
                output.WriteLine($"Windows qWAVE result {first.VideoQosResult}");
                Assert.True(first.VideoQosResult >= 0);
            }
            else Assert.Null(first.VideoQosResult);

            Assert.Equal(content, await client.GetByteArrayAsync(server.Url));
            var next = Assert.IsType<MediaTransfer>(server.InspectTransfer());
            Assert.Equal(first.Id + 1, next.Id);
            Assert.Equal(first.VideoQosResult, next.VideoQosResult);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task RegistersOncePerConnectionAndLeavesSocketOwnershipWithKestrel()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, limit.Token);
        using var peer = await listener.AcceptTcpClientAsync(limit.Token);
        var context = new DefaultHttpContext();
        using var closed = new CancellationTokenSource();
        var features = new ConnectionFeatures();
        Assert.Null(VideoQos.TryAttach(context, peer.Client));
        context.Features.Set<IConnectionItemsFeature>(features);
        context.Features.Set<IConnectionLifetimeFeature>(features);
        Assert.Null(VideoQos.TryAttach(context, peer.Client));
        features.ConnectionClosed = closed.Token;
        Assert.Null(VideoQos.TryAttach(context, null));
        var first = VideoQos.TryAttach(context, peer.Client);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(first);
            Assert.Same(first, VideoQos.TryAttach(context, peer.Client));
            await closed.CancelAsync();
            await first.Completion.WaitAsync(limit.Token);
        }
        else Assert.Null(first);
        byte[] content = [1, 2, 3];
        await peer.GetStream().WriteAsync(content, limit.Token);
        var received = new byte[content.Length];
        await client.GetStream().ReadExactlyAsync(received, limit.Token);
        Assert.Equal(content, received);
    }

    private sealed class ConnectionFeatures : IConnectionItemsFeature, IConnectionLifetimeFeature
    {
        public IDictionary<object, object?> Items { get; set; } = new Dictionary<object, object?>();
        public CancellationToken ConnectionClosed { get; set; }
        public void Abort() => throw new InvalidOperationException("The QoS helper must never abort the connection.");
    }
}
