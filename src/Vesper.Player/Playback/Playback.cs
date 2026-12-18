using Vesper.Core;
using Vesper.Server;

namespace Vesper.Player;

public sealed class Playback : IAsyncDisposable
{
    private readonly MediaServer? server;
    private readonly ProgressiveEncoding? encoding;
    private readonly DirectoryInfo? scratch;
    private DesktopExtension? Extension { get; init; }
    private int disposed;
    public IPlaybackSession Session { get; }
    public MediaSource Source { get; }
    internal VideoInfo? DownloadInfo { get; private init; }
    public bool WaitingForRequest => server is { HasRequests: false };
    public long? BytesSent => server?.BytesSent;
    internal int? VideoKbps => server?.VideoKbps;
    internal CaptureTelemetry? Capture => encoding?.Capture;
    internal long InterruptedTransfer => server?.InterruptedTransfer ?? 0;
    internal TimeSpan StreamOffset { get; private init; }
    public TimeSpan? PreparedThrough => Source.IsLive ? null : StreamOffset + encoding?.PreparedThrough;
    internal Task CheckHealthAsync()
    {
        Extension?.CheckHealth();
        return encoding?.CheckHealthAsync() ?? Task.CompletedTask;
    }
    public TransferSample? SampleTransfer() => server?.SampleTransfer();

    private Playback(MediaServer? server, DirectoryInfo? scratch, ProgressiveEncoding? encoding,
        IPlaybackSession session, MediaSource source)
    {
        this.server = server;
        this.scratch = scratch;
        this.encoding = encoding;
        Session = session;
        Source = source;
    }

    public static async Task<Playback> StartAsync(IReceiverProvider provider, Receiver receiver, Video video,
        PlaybackMode mode, IProgress<string> progress, CancellationToken ct, TimeSpan? duration = null,
        TimeSpan? startPosition = null, Action<MediaServer, TimeSpan>? serverStarted = null)
    {
        DirectoryInfo? scratch = null;
        MediaServer? server = null;
        ProgressiveEncoding? encoding = null;
        IPlaybackSession? session = null;
        DesktopExtension? extension = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (video.Capture != null && (mode != PlaybackMode.Direct || duration.HasValue || startPosition.HasValue))
                throw new ArgumentException("Live screen sharing does not have a playback mode or a saved position.");
            var adaptive = mode == PlaybackMode.Adaptive4K;
            if (adaptive && (!mode.SupportsReceiver(receiver.Kind) || !mode.SupportsSource(video)))
                throw new ArgumentException("Adaptive 4K needs a DLNA TV and a local file or YouTube link.", nameof(mode));
            if (startPosition < TimeSpan.Zero || startPosition >= duration || (startPosition > TimeSpan.Zero && video.FilePath == null))
                throw new ArgumentOutOfRangeException(nameof(startPosition));
            string title = video.Title;
            VideoInfo? downloadInfo = null;
            if (video.IsPage)
            {
                scratch = Directory.CreateTempSubdirectory("Vesper-");
                video = await MediaTools.DownloadAsync(video, scratch.FullName, progress, ct);
                downloadInfo = await MediaTools.ProbeAsync(video.FilePath!, ct);
                duration = downloadInfo?.Duration ?? duration;
                if (!adaptive) mode = PlaybackMode.Direct;
            }

            MediaSource source;
            TimeSpan streamOffset = TimeSpan.Zero;
            if (video.Capture != null || (mode.IsProgressive() && video.FilePath != null))
            {
                bool useHls = receiver.Kind == ReceiverKind.Cast;
                if (video.Capture is { } target)
                {
                    if (target.Kind == CaptureKind.ExtendedDesktop)
                    {
                        progress.Report("Extending your desktop…");
                        extension = await DesktopExtension.OpenAsync(WindowsDisplays.Instance, target, ct);
                        target = extension.Target;
                    }
                    // A local window caption may contain private document names.
                    title = target.Kind == CaptureKind.Window ? "Shared window" : "Shared screen";
                    progress.Report("Starting screen sharing…");
                    if (useHls) scratch = Directory.CreateTempSubdirectory("Vesper-");
                    encoding = new ProgressiveEncoding(target, scratch?.FullName, progress, ct);
                }
                else
                {
                    progress.Report(adaptive ? "Preparing adaptive video…" : "Preparing the first few seconds…");
                    scratch ??= Directory.CreateTempSubdirectory("Vesper-");
                    streamOffset = startPosition ?? TimeSpan.Zero;
                    encoding = new ProgressiveEncoding(video.FilePath!, scratch.FullName, streamOffset, useHls, adaptive);
                }
                // Negotiate while the encoder is producing the first segments.
                var transportType = await TransportTypeAsync(provider, receiver, ct);
                server = await encoding.StartServerAsync(receiver.Address, transportType, useHls, ct);
                source = new MediaSource(server.Url, title, server.ContentType,
                    Duration: duration - streamOffset, IsProgressive: true, IsLive: video.Capture != null);
            }
            else if (video.FilePath is { } path)
            {
                if (mode != PlaybackMode.Direct)
                {
                    scratch = Directory.CreateTempSubdirectory("Vesper-");
                    var copy = await MediaTools.ConvertAsync(path, scratch.FullName, mode, duration, progress, ct);
                    path = copy.FilePath!;
                }
                progress.Report("Starting the local stream…");
                var type = MediaServer.ContentTypeFor(path);
                if (type == SegmentedVideo.TransportType)
                    type = await TransportTypeAsync(provider, receiver, ct);
                server = await MediaServer.StartAsync(path, type, Network.RouteTo(receiver.Address), receiver.Address, ct,
                    closeResponse: receiver.Kind == ReceiverKind.Dlna, fastStart: mode == PlaybackMode.Direct);
                source = new MediaSource(server.Url, title, server.ContentType, new FileInfo(path).Length, duration);
            }
            else
            {
                var type = MediaServer.ContentTypeFor(video.Link!.AbsolutePath);
                source = new MediaSource(video.Link!, title, type);
            }

            if (server != null) serverStarted?.Invoke(server, streamOffset);
            progress.Report($"Connecting to {receiver.Name}…");
            ct.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(32));
            try
            {
                session = await provider.PlayAsync(receiver, source, timeout.Token);
            }
            catch (Exception ex) when (server is { HasRequests: false } && !ct.IsCancellationRequested)
            {
                throw new IOException("No video request reached this PC. " +
                    (ex is OperationCanceledException ? "The TV didn’t confirm the connection in time." : ex.Message), ex);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("The receiver timed out. Check that it is awake and try again.");
            }
            // A receiver may finish accepting Play just as the caller cancels.
            // Startup owns the session until it hands it to the caller.
            ct.ThrowIfCancellationRequested();
            if (!source.IsProgressive && startPosition is { TotalSeconds: > 0 } bookmark)
            {
                await ResumeFileAsync(session, server!, bookmark, progress, ct);
                ct.ThrowIfCancellationRequested();
            }
            return new Playback(server, scratch, encoding, session, source)
            {
                Extension = extension,
                StreamOffset = streamOffset,
                DownloadInfo = downloadInfo
            };
        }
        catch
        {
            if (session != null)
            {
                await TryStopAsync(session);
                try { await session.DisposeAsync(); }
                catch (Exception) { /* Preserve the startup error and still release local resources. */ }
            }
            await CleanupAsync(server, scratch, encoding, extension);
            throw;
        }
    }

    // Both failed startup and normal cancellation must give Stop its own
    // budget. The user's playback token is usually already cancelled here.
    internal static async Task<bool> TryStopAsync(IPlaybackSession session)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            await session.StopAsync(timeout.Token);
            return true;
        }
        catch (Exception) { return false; }
    }

    // Only local HTTP responses can be made to agree with the negotiated DIDL type.
    // The provider must never be able to supply arbitrary response header values.
    private static async Task<string> TransportTypeAsync(IReceiverProvider provider, Receiver receiver, CancellationToken ct)
    {
        if (receiver.Kind == ReceiverKind.Dlna && provider is ITransportStreamProvider capable &&
            await capable.GetTransportStreamTypeAsync(receiver, ct) == "video/mp2ts")
            return "video/mp2ts";
        return SegmentedVideo.TransportType;
    }

    // Renderers can acknowledge Play while the previous item is still loaded.
    // Wait for this URL to be read and for playback to start before seeking once.
    private static async Task ResumeFileAsync(IPlaybackSession session, MediaServer server, TimeSpan bookmark,
        IProgress<string> progress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            progress.Report("Waiting for the TV to load the video…");
            int failedPolls = 0;
            while (true)
            {
                if (server.BytesSent > 0)
                {
                    PlaybackStatus state;
                    try
                    {
                        state = await session.GetStatusAsync(timeout.Token);
                        failedPolls = 0;
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException or OperationCanceledException
                        && !timeout.IsCancellationRequested && ++failedPolls < 3)
                    {
                        await Task.Delay(350, timeout.Token);
                        continue;
                    }
                    if (state.State is PlaybackState.Error or PlaybackState.Ended)
                        throw new IOException(state.Message ?? "Playback ended before the TV could resume.");
                    if (state.State == PlaybackState.Paused ||
                        (state.State == PlaybackState.Playing && state.Position != TimeSpan.Zero))
                        break;
                }
                await Task.Delay(350, timeout.Token);
            }
            progress.Report("Seeking to the saved position…");
            timeout.Token.ThrowIfCancellationRequested();
            await session.SeekAsync(bookmark, timeout.Token);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            if (server.BytesSent == 0)
                throw new IOException("The TV didn’t begin downloading the video. Your saved position is unchanged.", ex);
            throw new IOException("The TV couldn’t resume this file. Select Weak Wi-Fi to resume from the PC.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { await Session.DisposeAsync(); }
        finally { await CleanupAsync(server, scratch, encoding, Extension); }
    }

    private static async Task CleanupAsync(MediaServer? server, DirectoryInfo? scratch, ProgressiveEncoding? encoding,
        DesktopExtension? extension)
    {
        // Stop serving before ending capture. Keep the display attached until the encoder has exited.
        using (extension)
        {
            try
            {
                await using (encoding)
                {
                    if (server != null) await server.DisposeAsync();
                }
            }
            finally
            {
                if (scratch != null) await DeleteScratchAsync(scratch);
            }
        }
    }

    private static async Task DeleteScratchAsync(DirectoryInfo scratch)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try { scratch.Delete(recursive: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 3) await Task.Delay(150);
            }
        }
    }
}
