using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections.Features;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;

namespace Vesper.Server;

/// <summary>One snapshot of the newest video GET. The HTTP range and TCP counters have different scopes.</summary>
public sealed record MediaTransfer(long Id, long Offset, long? Length, TransferSample? Socket,
    bool Interrupted, int? MaxRetrySeconds)
{
    /// <summary>Zero when Windows accepted the video flow, a Win32 error on refusal, or null if pending or unavailable.</summary>
    public int? VideoQosResult { get; init; }
}

/// <summary>One video, exposed to one receiver for the lifetime of a cast.</summary>
public sealed class MediaServer : IAsyncDisposable
{
    private const int ChunkSize = 128 * 1024;
    // Let disk reads run ahead of the socket. The first chunk is flushed straight away.
    // The transport applies backpressure if the receiver pauses or stops draining data.
    private const int ReadAheadBytes = 8 * 1024 * 1024;
    private const string Methods = "GET, HEAD, OPTIONS";
    private const string Features = "DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";
    private const string StreamingFeatures = "DLNA.ORG_OP=00;DLNA.ORG_CI=1;DLNA.ORG_FLAGS=01700000000000000000000000000000";
    private readonly WebApplication _app;
    private readonly SafeFileHandle? _file;
    private readonly Mp4FastStart? _fastStart;
    private readonly SegmentedVideo? _segments;
    private readonly LiveTransport? _transport;
    private readonly long _length;
    private readonly string _contentType;
    private readonly IPAddress _receiver;
    private readonly string _route;
    private readonly string _prefix;
    private readonly bool _closeResponse;
    private bool _disposed;
    private volatile bool _hasRequests;
    private long _bytesSent;
    private sealed record Request(long Id, long Offset, long? Length, Socket? Socket, int? MaxRetrySeconds,
        VideoQos? Qos, AdaptiveDelivery? Adaptive);
    private volatile Request? _current;
    private readonly Lock _transferGate = new();
    private long _nextTransfer;
    private long _interrupted;
    /// <summary>Identifies the newest media GET if it broke before the requested stream reached EOF.</summary>
    public long InterruptedTransfer
    {
        get
        {
            long id = Interlocked.Read(ref _interrupted);
            return id == Interlocked.Read(ref _nextTransfer) ? id : 0;
        }
    }

    public Uri Url { get; private set; } = null!;
    public string ContentType => _contentType;
    public bool HasRequests => _hasRequests;
    public int? VideoKbps => _current?.Adaptive?.VideoKbps;
    public TransferSample? SampleTransfer() => TransferSample.Read(_current?.Socket);

    public MediaTransfer? InspectTransfer()
    {
        var request = _current;
        if (request == null) return null;
        return new(request.Id, request.Offset, request.Length, TransferSample.Read(request.Socket),
            request.Id == InterruptedTransfer, request.MaxRetrySeconds)
        { VideoQosResult = request.Qos?.Result };
    }

    /// <summary>Bytes of video submitted to the network, including repeated reads after seeks.</summary>
    public long BytesSent => Interlocked.Read(ref _bytesSent);

    private MediaServer(WebApplication app, SafeFileHandle? file, SegmentedVideo? segments,
        string extension, string contentType, IPAddress receiver, bool closeResponse, Mp4FastStart? fastStart,
        LiveTransport? transport)
    {
        _app = app;
        _file = file;
        _fastStart = fastStart;
        _segments = segments;
        _transport = transport;
        _length = file is null ? 0 : RandomAccess.GetLength(file);
        _contentType = contentType;
        _receiver = receiver;
        _closeResponse = closeResponse;
        _prefix = $"/{Convert.ToHexString(RandomNumberGenerator.GetBytes(24))}/";
        _route = _prefix + "video" + extension;
        app.Run(ServeAsync);
    }

    public static Task<MediaServer> StartAsync(string path, string contentType,
        IPAddress localAddress, IPAddress receiverAddress, CancellationToken ct = default,
        bool closeResponse = false, bool fastStart = false)
        => StartCoreAsync(path, null, contentType, localAddress, receiverAddress, closeResponse, fastStart, ct);

    public static Task<MediaServer> StartProgressiveAsync(SegmentedVideo video, bool useHls,
        IPAddress localAddress, IPAddress receiverAddress, CancellationToken ct = default,
        string transportType = SegmentedVideo.TransportType)
    {
        if (transportType is not (SegmentedVideo.TransportType or "video/mp2ts"))
            throw new ArgumentOutOfRangeException(nameof(transportType));
        if (useHls && video.IsAdaptive)
            throw new ArgumentException("Adaptive delivery requires a continuous DLNA stream.", nameof(useHls));
        return StartCoreAsync(null, video, useHls ? SegmentedVideo.PlaylistType : transportType,
            localAddress, receiverAddress, !useHls, false, ct);
    }

    public static Task<MediaServer> StartLiveAsync(LiveTransport video, IPAddress localAddress, IPAddress receiverAddress,
        CancellationToken ct, string transportType = SegmentedVideo.TransportType)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (transportType is not (SegmentedVideo.TransportType or "video/mp2ts"))
            throw new ArgumentOutOfRangeException(nameof(transportType));
        return StartCoreAsync(null, null, transportType, localAddress, receiverAddress, true, false, ct, video);
    }

    private static async Task<MediaServer> StartCoreAsync(string? path, SegmentedVideo? segments, string contentType,
        IPAddress localAddress, IPAddress receiverAddress, bool closeResponse, bool fastStart, CancellationToken ct,
        LiveTransport? transport = null)
    {
        ct.ThrowIfCancellationRequested();
        if (localAddress.Equals(IPAddress.Any) || localAddress.Equals(IPAddress.IPv6Any))
            throw new ArgumentException("Select the PC address on the TV's network.", nameof(localAddress));

        // Keep queues small for live capture and segment-by-segment bitrate changes.
        int bufferSize = transport != null ? 32 * 1024
            : segments is { IsAdaptive: true } or { IsLive: true } ? ChunkSize : ReadAheadBytes;
        // Avoid inheriting configured HTTP endpoints, environment settings or appsettings files from the host.
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseSockets(sockets =>
        {
            sockets.NoDelay = true;
            sockets.MaxWriteBufferSize = bufferSize;
            if (OperatingSystem.IsWindows() && closeResponse)
                sockets.CreateBoundListenSocket = BindRendererSocket;
        })
            .UseKestrelCore().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            // VIDAA sends an opaque non-UTF-8 Cookie on some media GETs. Kestrel
            // rejects it before routing. Decode just this unused field one byte
            // per character. Peer and random URL validation remain mandatory.
            if (closeResponse)
                options.RequestHeaderEncodingSelector = static name =>
                    name.Equals(HeaderNames.Cookie, StringComparison.OrdinalIgnoreCase) ? System.Text.Encoding.Latin1 : null;
            options.Limits.MaxConcurrentConnections = 12;
            options.Limits.MaxResponseBufferSize = bufferSize;
            options.Limits.MaxRequestBodySize = 0;
            options.Limits.MinResponseDataRate = null; // A paused player can leave a request open.
            options.Listen(localAddress, 0, listen => listen.Protocols = HttpProtocols.Http1);
        });

        string extension = path == null ? contentType == SegmentedVideo.PlaylistType ? ".m3u8" : ".ts"
            : ContentTypeFor(path) == "application/octet-stream" ? "" : Path.GetExtension(path).ToLowerInvariant();
        var file = path == null ? null : File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, FileOptions.Asynchronous | FileOptions.SequentialScan);
        WebApplication? app = null;
        try
        {
            app = builder.Build();
            var layout = fastStart && file != null && contentType == "video/mp4" && extension is ".mp4" or ".m4v"
                ? await Mp4FastStart.TryCreateAsync(file, ct).ConfigureAwait(false) : null;
            var server = new MediaServer(app, file, segments, extension, contentType, receiverAddress, closeResponse, layout, transport);
            await app.StartAsync(ct).ConfigureAwait(false);
            server.Url = new Uri(new Uri(app.Urls.Single()), server._route);
            return server;
        }
        catch
        {
            file?.Dispose();
            if (app is not null)
                await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task ServeAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        var path = request.Path.Value ?? "";
        var hls = _segments != null && _contentType == SegmentedVideo.PlaylistType;
        int part = -1;
        if (!_receiver.Equals(context.Connection.RemoteIpAddress) ||
            (path != _route && !(hls && path.StartsWith(_prefix, StringComparison.Ordinal)
                && SegmentedVideo.TryParsePart(path.AsSpan(_prefix.Length), out part))))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method))
        {
            response.Headers.Allow = Methods;
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        _hasRequests = true;
        var headers = response.Headers;
        // A metadata probe can reuse the connection for the actual transfer.
        // Keep the explicit EOF workaround for legacy renderers on media GET.
        if (_closeResponse && HttpMethods.IsGet(request.Method)) headers.Connection = "close";
        headers.AccessControlAllowOrigin = "*";
        if (HttpMethods.IsOptions(request.Method))
        {
            headers.AccessControlAllowMethods = Methods;
            headers.AccessControlAllowHeaders = "Range, If-Range, Content-Type, Accept";
            headers["Access-Control-Allow-Private-Network"] = "true";
            response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        headers.AccessControlExposeHeaders = "Content-Length, Content-Range, Accept-Ranges";
        headers.CacheControl = "private, no-store";
        headers["transferMode.dlna.org"] = "Streaming";
        headers["contentFeatures.dlna.org"] = _file != null ? Features : StreamingFeatures;
        response.ContentType = part < 0 ? _contentType : SegmentedVideo.TransportType;
        using var stop = _app.Lifetime.ApplicationStopping.Register(context.Abort);
        if (_file != null)
        {
            await ServeFileAsync(context, _file, _length);
            return;
        }

        if (hls)
        {
            var filePath = part < 0 ? _segments!.PlaylistPath : _segments!.SegmentPath(part);
            try
            {
                // Allow the encoder to atomically replace a playlist even during a read.
                using var handle = SegmentedVideo.OpenPart(filePath);
                await ServeFileAsync(context, handle, RandomAccess.GetLength(handle), countVideo: part >= 0);
            }
            catch (Exception ex) when (!response.HasStarted && ex is FileNotFoundException or DirectoryNotFoundException)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
            }
            catch (Exception ex) when (_segments!.IsLive && !response.HasStarted &&
                ex is IOException or UnauthorizedAccessException)
            {
                response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                headers.RetryAfter = "1";
            }
            return;
        }

        // A DLNA receiver gets one continuous transport stream. Each GET starts
        // at the live edge for capture, or at the beginning for a movie.
        headers.AcceptRanges = "none";
        if (HttpMethods.IsHead(request.Method)) return;
        var adaptive = _segments?.IsAdaptive == true ? new AdaptiveDelivery() : null;
        var continuity = adaptive != null ? new TransportContinuity() : null;
        var socket = adaptive != null ? context.Features.Get<IConnectionSocketFeature>()?.Socket : null;
        long id = TrackConnection(context, 0, null, adaptive);
        var ct = context.RequestAborted;
        bool complete = false;
        try
        {
            await response.StartAsync(ct);
            if (_transport != null)
            {
                complete = await SendLiveAsync(context, _transport, ct);
                return;
            }
            int next = 0;
            while (await _segments!.OpenNextAsync(next, adaptive?.Variant ?? 0, ct) is { } partToSend)
            {
                using var segment = partToSend.Handle;
                next = partToSend.Index + 1;
                long length = RandomAccess.GetLength(segment);
                var before = TransferSample.Read(socket);
                long start = Stopwatch.GetTimestamp();
                if (!await CopyBytesAsync(context, segment, 0, length, true, continuity)) return;
                adaptive?.Observe(length, Stopwatch.GetElapsedTime(start), before, TransferSample.Read(socket));
            }
            complete = true;
        }
        finally { if (!complete) MarkInterrupted(id); }
    }

    private async Task<bool> SendLiveAsync(HttpContext context, LiveTransport transport, CancellationToken ct)
    {
        var writer = context.Response.BodyWriter;
        // The global minimum response rate is disabled for paused movies. A stalled
        // live socket should instead reconnect to a current picture.
        var limit = TimeSpan.FromSeconds(5);
        using var stalled = new CancellationTokenSource(limit);
        using var abort = stalled.Token.Register(context.Abort);
        long cursor = -1;
        while (true)
        {
            const int chunk = 32 * 1024;
            var memory = writer.GetMemory(chunk)[..chunk];
            var (next, count) = await transport.ReadAsync(cursor, memory, ct);
            writer.Advance(count);
            if (count == 0) return true;
            cursor = next;
            Interlocked.Add(ref _bytesSent, count);
            var flushed = await writer.FlushAsync(ct);
            if (flushed.IsCanceled || flushed.IsCompleted) return false;
            stalled.CancelAfter(limit);
        }
    }

    private async Task ServeFileAsync(HttpContext context, SafeFileHandle file, long length, bool countVideo = true)
    {
        var request = context.Request;
        var response = context.Response;
        var headers = response.Headers;
        headers.AcceptRanges = "bytes";
        long offset = 0, count = length;
        // Serve single byte ranges. Ignore unsupported multipart ranges and unverified validators.
        if (!request.Headers.ContainsKey(HeaderNames.IfRange) &&
            RangeHeaderValue.TryParse(request.Headers.Range.ToString(), out var range) &&
            range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) && range.Ranges.Count == 1)
        {
            var part = range.Ranges.Single();
            offset = part.From ?? Math.Max(0, length - part.To!.Value);
            if (offset >= length)
            {
                response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                headers.ContentRange = $"bytes */{length}";
                response.ContentLength = 0;
                return;
            }
            long last = part.From.HasValue && part.To.HasValue ? Math.Min(length - 1, part.To.Value) : length - 1;
            count = last - offset + 1;
            response.StatusCode = StatusCodes.Status206PartialContent;
            headers.ContentRange = $"bytes {offset}-{last}/{length}";
        }

        response.ContentLength = count;
        if (HttpMethods.IsHead(request.Method) || count == 0)
            return;

        long id = countVideo ? TrackConnection(context, offset, count) : 0;
        bool complete = false;
        try
        {
            await response.StartAsync(context.RequestAborted);
            complete = await CopyBytesAsync(context, file, offset, count, countVideo);
        }
        finally { if (!complete && id > 0) MarkInterrupted(id); }
    }

    private void MarkInterrupted(long id)
    {
        lock (_transferGate)
        {
            if (id == _nextTransfer) Interlocked.Exchange(ref _interrupted, id);
        }
    }

    private static Socket BindRendererSocket(EndPoint endpoint)
    {
        var socket = SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
        // SIO_TCP_INITIAL_RTO (mstcpip.h). Only tune the app's DLNA listener.
        // Retry an unanswered SYN+ACK earlier than the receiver's HTTP deadline.
        const int initialRto = unchecked((int)0x98000011);
        byte[] settings = new byte[4];
        BitConverter.TryWriteBytes(settings, (ushort)450);
        settings[2] = 5;
        try { socket.IOControl(initialRto, settings, null); }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException) { }
        return socket;
    }

    private long TrackConnection(HttpContext context, long offset, long? length, AdaptiveDelivery? adaptive = null)
    {
        var socket = context.Features.Get<IConnectionSocketFeature>()?.Socket;
        var qos = VideoQos.TryAttach(context, socket);
        if (_transport != null && socket != null)
        {
            // Bound queued old pictures below Kestrel too. The native TCP buffer can grow independently.
            try { socket.SendBufferSize = 64 * 1024; }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or PlatformNotSupportedException) { }
        }
        // Long retries suit a buffered movie. A live reconnect needs a fresh frame.
        var retry = _closeResponse && _transport == null && _segments?.IsLive != true && socket != null && OperatingSystem.IsWindows()
            ? ConfigureRendererRetry(socket) : null;
        lock (_transferGate)
        {
            long id = Interlocked.Increment(ref _nextTransfer);
            _current = new(id, offset, length, socket, retry, qos, adaptive);
            return id;
        }
    }

    private static int? ConfigureRendererRetry(Socket socket)
    {
        // Windows TCP_MAXRT (ws2ipdef.h) is per socket and expressed in seconds.
        // A TV can hold more video than the default retransmission period covers.
        // Keep retrying through temporary outages while keeping Stop immediate.
        const SocketOptionName maxRetransmitTime = (SocketOptionName)5;
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Tcp, maxRetransmitTime, 600);
            return socket.GetSocketOption(SocketOptionLevel.Tcp, maxRetransmitTime) as int?;
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or PlatformNotSupportedException)
        {
            // A system that does not support this hint can retain its default.
            return null;
        }
    }

    private async Task<bool> CopyBytesAsync(HttpContext context, SafeFileHandle file, long offset, long count,
        bool countVideo, TransportContinuity? continuity = null)
    {
        var ct = context.RequestAborted;
        var writer = context.Response.BodyWriter;
        long prefixLength = _fastStart?.PrefixLength ?? 0;
        int shift = _fastStart?.Shift ?? 0;
        while (count > 0)
        {
            // Read directly into the response pipe. Each seek has an independent offset on the same handle.
            const int alignedChunk = ChunkSize - ChunkSize % TransportContinuity.PacketSize;
            var size = (int)Math.Min(count, continuity == null ? ChunkSize : alignedChunk);
            var target = writer.GetMemory(size)[..size];
            var read = offset < prefixLength
                ? await _fastStart!.ReadPrefixAsync(file, target, offset, ct)
                : await RandomAccess.ReadAsync(file, target, offset - shift, ct);
            if (read == 0)
                throw new EndOfStreamException("The selected video was truncated during playback.");
            if (continuity != null)
            {
                // A short asynchronous read must not split a 188-byte packet.
                while (read < size)
                {
                    int extra = await RandomAccess.ReadAsync(file, target[read..], offset + read, ct);
                    if (extra == 0) throw new EndOfStreamException("Incomplete video segment.");
                    read += extra;
                }
                continuity.Rewrite(target.Span[..read]);
            }

            writer.Advance(read);
            if (countVideo) Interlocked.Add(ref _bytesSent, read);
            var flushed = await writer.FlushAsync(ct);
            if (flushed.IsCanceled || flushed.IsCompleted)
                return false;
            offset += read;
            count -= read;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;
        try
        {
            await _app.StopAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        finally
        {
            _file?.Dispose();
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }

    public static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mkv" => "video/x-matroska",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".avi" => "video/x-msvideo",
        ".wmv" => "video/x-ms-wmv",
        ".mpg" or ".mpeg" or ".vob" or ".mpe" => "video/mpeg",
        ".ts" or ".m2ts" or ".mts" => "video/mp2t",
        ".ogv" => "video/ogg",
        ".3gp" => "video/3gpp",
        ".flv" => "video/x-flv",
        _ => "application/octet-stream"
    };
}
