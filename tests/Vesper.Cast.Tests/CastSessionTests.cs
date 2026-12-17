using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vesper.Core;

namespace Vesper.Cast.Tests;

public sealed class CastSessionTests
{
    private static readonly MediaSource Movie = new(
        new Uri("http://127.0.0.1:7900/stream/abc.mp4?token=xyz"), "Movie 🔊", "video/mp4",
        12345678, TimeSpan.FromSeconds(501));
    private static readonly MediaSource Playlist = new(
        new Uri("http://127.0.0.1:7900/stream/abc/media.m3u8"), "Movie 🔊", "application/vnd.apple.mpegurl",
        Duration: TimeSpan.FromSeconds(501), IsProgressive: true);

    [Fact]
    public async Task IpLookupConfirmsCastSupportWithoutLaunching()
    {
        await using var mock = new MockTv();
        var result = await CastProvider.ProbeAsync(IPAddress.Loopback, mock.Device.Endpoint.Port, mock.Token);
        Assert.Equal(mock.Device, result);
        await mock.Done;
        Assert.False(mock.Launched);
    }

    [Fact]
    public async Task LaunchAndPlaybackControlOverLoopbackTls()
    {
        await using var mock = new MockTv();
        var ct = mock.Token;
        await using (var player = await new CastProvider().PlayAsync(mock.Device, Movie, ct))
        {
            var status = await player.GetStatusAsync(ct);
            Assert.Equal(PlaybackState.Playing, status.State);
            Assert.Equal(TimeSpan.FromSeconds(501.5), status.Duration);
            await player.PauseAsync(ct);
            Assert.Equal(PlaybackState.Paused, (await player.GetStatusAsync(ct)).State);
            await player.SeekAsync(TimeSpan.FromSeconds(140.25), ct);
            var paused = await player.GetStatusAsync(ct);
            Assert.Equal(TimeSpan.FromSeconds(140.25), paused.Position);
            Assert.Equal(TimeSpan.FromSeconds(501.5), paused.Duration);
            Assert.Equal(PlaybackState.Paused, paused.State);
            await player.ResumeAsync(ct);
            Assert.Equal(PlaybackState.Playing, (await player.GetStatusAsync(ct)).State);
            await player.StopAsync(ct);
            Assert.Equal(PlaybackState.Stopped, (await player.GetStatusAsync(ct)).State);
        }
        await mock.Done;
        Assert.True(mock.Launched);
        Assert.True(mock.Loaded);
        Assert.True(mock.HeartbeatAnswered);
        Assert.True(mock.Stopped);
    }

    [Fact]
    public async Task AttachesToRunningReceiverAndDisconnectsWithoutStopping()
    {
        await using var mock = new MockTv { AlreadyRunning = true };
        var player = await new CastProvider().PlayAsync(mock.Device, Movie, mock.Token);
        await player.DisposeAsync();
        await player.DisposeAsync();
        await mock.Done;
        Assert.False(mock.Launched);
        Assert.True(mock.Loaded);
        Assert.False(mock.Stopped);
    }

    [Fact]
    public async Task FailedLoadIsReportedAndSocketReleased()
    {
        await using var mock = new MockTv { FailLoad = true };
        var ex = await Assert.ThrowsAsync<IOException>(() =>
            new CastProvider().PlayAsync(mock.Device, Movie, mock.Token));
        Assert.Contains("format", ex.Message);
        await mock.Done;
    }

    [Fact]
    public async Task PreservesFinalStateFromBroadcast()
    {
        await using var mock = new MockTv { FinishOnSeek = true };
        await using var player = await new CastProvider().PlayAsync(mock.Device, Movie, mock.Token);
        await player.SeekAsync(TimeSpan.FromSeconds(501), mock.Token);
        Assert.Equal(PlaybackState.Ended, (await player.GetStatusAsync(mock.Token)).State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GeneratedPlaylistStartsAtZeroAndPreservesSourceDuration(bool knownDuration)
    {
        var source = Playlist with { Duration = knownDuration ? Playlist.Duration : null };
        await using var mock = new MockTv { Expected = source, AlreadyRunning = true };
        await using (var player = await new CastProvider().PlayAsync(mock.Device, source, mock.Token))
        {
            var status = await player.GetStatusAsync(mock.Token);
            Assert.Equal(PlaybackState.Playing, status.State);
            Assert.Equal(TimeSpan.Zero, status.Position);
            Assert.Equal(source.Duration, status.Duration);
            await player.StopAsync(mock.Token);
            await player.StopAsync(mock.Token);
        }
        await mock.Done;
        Assert.True(mock.Loaded);
        Assert.True(mock.Stopped);
        Assert.Equal(["LOAD", "GET_STATUS", "STOP"], mock.Commands);
    }

    [Fact]
    public async Task ScreenSharingJoinsTheLiveEdge()
    {
        var live = Playlist with { Duration = null, IsLive = true };
        await using var mock = new MockTv { Expected = live };
        await using var player = await new CastProvider().PlayAsync(mock.Device, live, mock.Token);
        Assert.Null((await player.GetStatusAsync(mock.Token)).Duration);
    }

    [Fact]
    public async Task ExistingPlaylistLinksKeepTheirOwnFormatAndStartingPosition()
    {
        var external = Playlist with { IsProgressive = false, Duration = null };
        await using var mock = new MockTv { Expected = external };
        await using var player = await new CastProvider().PlayAsync(mock.Device, external, mock.Token);
        Assert.Equal(PlaybackState.Playing, (await player.GetStatusAsync(mock.Token)).State);
    }

    [Fact]
    public async Task LoadRejectsMismatchedContentWithoutTouchingOtherPlayback()
    {
        await using var mock = new MockTv { Expected = Playlist, OtherPlayback = "LOAD" };
        await Assert.ThrowsAsync<IOException>(() => new CastProvider().PlayAsync(mock.Device, Playlist, mock.Token));
        await mock.Done;
        Assert.Equal(["LOAD"], mock.Commands);
    }

    [Fact]
    public async Task ReusedSessionIdForAnotherVideoEndsLocalControl()
    {
        await using var mock = new MockTv { Expected = Playlist, OtherPlayback = "GET_STATUS" };
        await using (var player = await new CastProvider().PlayAsync(mock.Device, Playlist, mock.Token))
        {
            Assert.Equal(PlaybackState.Stopped, (await player.GetStatusAsync(mock.Token)).State);
            await player.ResumeAsync(mock.Token);
            await player.SeekAsync(TimeSpan.FromMinutes(1), mock.Token);
            await player.StopAsync(mock.Token);
        }
        await mock.Done;
        Assert.Equal(["LOAD", "GET_STATUS"], mock.Commands);
    }

    [Fact]
    public async Task ClosedTransportFailsPromptlySoEncoderCanBeReleased()
    {
        await using var mock = new MockTv { Expected = Playlist, CloseOnPoll = true };
        await using var player = await new CastProvider().PlayAsync(mock.Device, Playlist, mock.Token);
        Assert.Equal(PlaybackState.Error, (await player.GetStatusAsync(mock.Token)).State);
        await player.StopAsync(mock.Token);
        await mock.Done;
        Assert.Equal(["LOAD", "GET_STATUS"], mock.Commands);
    }

    [Fact]
    public async Task CancelDuringUnconfirmedLoadOnlyDisconnects()
    {
        using var cancel = new CancellationTokenSource();
        await using var mock = new MockTv { Expected = Playlist, CancelBeforeLoadReply = cancel.Cancel };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(mock.Token, cancel.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CastProvider().PlayAsync(mock.Device, Playlist, deadline.Token));
        await mock.Done;
        Assert.Equal(["LOAD"], mock.Commands);
    }

    [Fact]
    public async Task DelayedEndForPreviousVideoDoesNotEndNewPlaylist()
    {
        await using var mock = new MockTv { Expected = Playlist, DelayedIdle = true, FinishOnSeek = true };
        await using var player = await new CastProvider().PlayAsync(mock.Device, Playlist, mock.Token);
        Assert.Equal(PlaybackState.Buffering, (await player.GetStatusAsync(mock.Token)).State);
        Assert.Equal(PlaybackState.Playing, (await player.GetStatusAsync(mock.Token)).State);
        await player.SeekAsync(TimeSpan.FromSeconds(501), mock.Token);
        Assert.Equal(PlaybackState.Ended, (await player.GetStatusAsync(mock.Token)).State);
        await player.StopAsync(mock.Token);
        Assert.False(mock.Stopped);
    }

    private sealed class MockTv : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(8));
        public CancellationToken Token => _deadline.Token;
        public Receiver Device { get; }
        public Task Done { get; }
        public bool AlreadyRunning { get; init; }
        public MediaSource Expected { get; init; } = Movie;
        public string? OtherPlayback { get; init; }
        public bool CloseOnPoll { get; init; }
        public Action? CancelBeforeLoadReply { get; init; }
        public bool DelayedIdle { get; init; }
        public List<string> Commands { get; } = [];
        public bool FailLoad { get; init; }
        public bool FinishOnSeek { get; init; }
        public bool Launched { get; private set; }
        public bool Loaded { get; private set; }
        public bool HeartbeatAnswered { get; private set; }
        public bool Stopped { get; private set; }

        public MockTv()
        {
            _listener.Start();
            Device = CastProvider.Device(IPAddress.Loopback, ((IPEndPoint)_listener.LocalEndpoint).Port);
            Done = RespondAsync();
        }

        private async Task RespondAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync(Token);
            client.NoDelay = true;
            using var stream = new SslStream(client.GetStream());
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
            using var ephemeral = request.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddDays(1));
            // Schannel needs a key container for the duration of the handshake.
            using var cert = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, Token);
            const string app = "app-test-01";
            bool platformConnected = false, mediaConnected = false;
            string state = "BUFFERING";
            double time = 0;
            while (true)
            {
                CastFrame frame;
                try { frame = await CastFrame.ReadAsync(stream, Token); }
                catch (IOException) { return; }
                var body = frame.Body;
                var type = body.GetProperty("type").GetString();
                if (frame.Namespace == CastChannel.ConnectionNs)
                {
                    Assert.Equal("CONNECT", type);
                    if (frame.Destination == CastChannel.Platform)
                    {
                        platformConnected = true;
                        await Respond(new { type = "PING" }, CastChannel.HeartbeatNs);
                    }
                    else
                    {
                        Assert.Equal(app, frame.Destination);
                        mediaConnected = true;
                    }
                    continue;
                }
                Assert.True(platformConnected);
                if (frame.Namespace == CastChannel.HeartbeatNs)
                {
                    if (type == "PONG") HeartbeatAnswered = true;
                    if (type == "PING") await Respond(new { type = "PONG" });
                    continue;
                }
                int requestId = body.GetProperty("requestId").GetInt32();
                if (frame.Namespace == CastChannel.ReceiverNs)
                {
                    Assert.Equal(CastChannel.Platform, frame.Destination);
                    if (type == "LAUNCH")
                    {
                        Launched = true;
                        Assert.Equal("CC1AD845", body.GetProperty("appId").GetString());
                    }
                    else Assert.Equal("GET_STATUS", type);
                    object[] apps = AlreadyRunning || Launched
                        ? [new { appId = "CC1AD845", transportId = app, sessionId = "session-01" }] : [];
                    await Respond(new { type = "RECEIVER_STATUS", requestId, status = new { applications = apps } });
                    continue;
                }

                Assert.True(mediaConnected);
                Assert.Equal(CastChannel.MediaNs, frame.Namespace);
                Assert.Equal(app, frame.Destination);
                Assert.Equal("session-01", body.GetProperty("sessionId").GetString());
                Commands.Add(type!);
                if (type != "LOAD") Assert.Equal(42, body.GetProperty("mediaSessionId").GetInt32());
                string? reportedState = null;
                switch (type)
                {
                    case "LOAD":
                        var media = body.GetProperty("media");
                        Assert.Equal(Expected.Url.AbsoluteUri, media.GetProperty("contentId").GetString());
                        Assert.Equal(Expected.Title, media.GetProperty("metadata").GetProperty("title").GetString());
                        Assert.Equal(Expected.ContentType, media.GetProperty("contentType").GetString());
                        if (Expected.IsProgressive)
                        {
                            Assert.Equal("LIVE", media.GetProperty("streamType").GetString());
                            Assert.Equal("ts", media.GetProperty("hlsSegmentFormat").GetString());
                            Assert.Equal("mpeg2_ts", media.GetProperty("hlsVideoSegmentFormat").GetString());
                            if (Expected.IsLive) Assert.False(body.TryGetProperty("currentTime", out _));
                            else Assert.Equal(0, body.GetProperty("currentTime").GetDouble());
                            Assert.False(media.TryGetProperty("duration", out _));
                        }
                        else
                        {
                            Assert.Equal("BUFFERED", media.GetProperty("streamType").GetString());
                            Assert.False(body.TryGetProperty("currentTime", out _));
                            Assert.False(media.TryGetProperty("hlsSegmentFormat", out _));
                        }
                        Assert.True(body.GetProperty("autoplay").GetBoolean());
                        if (CancelBeforeLoadReply is not null)
                        {
                            CancelBeforeLoadReply();
                            continue;
                        }
                        if (FailLoad)
                        {
                            await Respond(new { type = "LOAD_FAILED", requestId });
                            continue;
                        }
                        Loaded = true;
                        var old = new { mediaSessionId = 71, playerState = "IDLE", idleReason = "INTERRUPTED" };
                        await Respond(new { type = "MEDIA_STATUS", requestId = 0, status = new[] { old } });
                        state = "PLAYING";
                        if (Expected.IsProgressive) reportedState = "IDLE";
                        break;
                    case "PAUSE": state = "PAUSED"; break;
                    case "PLAY": state = "PLAYING"; break;
                    case "STOP": Stopped = true; state = "IDLE"; break;
                    case "SEEK":
                        time = body.GetProperty("currentTime").GetDouble();
                        if (FinishOnSeek)
                        {
                            var idle = new { mediaSessionId = 42, playerState = "IDLE", idleReason = "FINISHED" };
                            await Respond(new { type = "MEDIA_STATUS", requestId = 0, status = new[] { idle } });
                            await Respond(new { type = "MEDIA_STATUS", requestId, status = Array.Empty<object>() });
                            continue;
                        }
                        break;
                    default:
                        Assert.Equal("GET_STATUS", type);
                        if (CloseOnPoll) return;
                        if (DelayedIdle && Commands.Count == 2)
                        {
                            var late = new { mediaSessionId = 71, playerState = "IDLE", idleReason = "INTERRUPTED" };
                            await Respond(new { type = "MEDIA_STATUS", requestId = 0, status = new[] { late } });
                            reportedState = "IDLE";
                        }
                        break;
                }
                var contentId = type == OtherPlayback ? "http://127.0.0.1/other-video.mp4" : Expected.Url.AbsoluteUri;
                object value = new
                {
                    mediaSessionId = 42,
                    playerState = reportedState ?? state,
                    currentTime = time,
                    media = type == "LOAD" || Expected.IsProgressive
                        ? new { contentId, duration = Expected.IsProgressive ? 7.5 : 501.5 } : null
                };
                await Respond(new { type = "MEDIA_STATUS", requestId, status = new[] { value } });

                ValueTask Respond(object payload, string? ns = null) =>
                    stream.WriteAsync(CastFrame.Encode(frame.Destination, frame.Source, ns ?? frame.Namespace, payload), Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try { await Done; }
            finally { _deadline.Dispose(); }
        }
    }
}
