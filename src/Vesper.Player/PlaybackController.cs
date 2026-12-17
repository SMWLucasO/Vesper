using System.Diagnostics;
using Vesper.Core;
using Vesper.Server;

namespace Vesper.Player;

public record PlayerUpdate(PlaybackStatus Status, long? BytesSent, bool WaitingForRequest, TimeSpan? PreparedThrough = null)
{
    // Some VIDAA receivers say PLAYING immediately after accepting the URI, even
    // while showing a connection spinner with no duration and no progress.
    public bool IsStarting => BytesSent == 0 ||
        (!IsLive && Status.State == PlaybackState.Playing && Status.Position == TimeSpan.Zero);
    public bool IsLive { get; init; }
    public double? CaptureFps { get; init; }
    public string? CaptureEncoder { get; init; }
    public bool IsStalled { get; init; }
    public VideoInfo? DownloadInfo { get; init; }
    public int? VideoKbps { get; init; }
}

/// <summary>Serializes remote commands and observation for one play request, including its cleanup.</summary>
public sealed class PlaybackController
{
    public const string NoStatus = "The TV isn’t reporting playback status. You can still stop the stream.";
    private const string WaitingForTransfer = "Waiting for video transfer. Check the TV for an access prompt.";
    private const string WaitingForPlayback = "The TV hasn’t started playback. Check the TV for a connection error.";
    // On a lossy Wi-Fi link an incoming connection can still be handshaking
    // while the renderer reports STOPPED. Keep the original URL alive.
    private static readonly TimeSpan FirstRequestGrace = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Playback? active;
    private int started;
    public Action<PlayerUpdate>? Updated { get; init; }
    public Action<string>? Warning { get; init; }
    public Action<string>? WarningResolved { get; init; }
    // Null status means that the poll failed. This is not a zero position or
    // proof of buffering. Socket counters are for the most recent GET only.
    public Action<PlaybackStatus?, long?, TransferSample?>? Sampled { get; init; }
    public Action<MediaServer, TimeSpan>? ServerStarted { get; init; }
    public bool Completed { get; private set; }

    public async Task RunAsync(IReceiverProvider provider, Receiver tv, Video video, PlaybackMode mode,
        IProgress<string> progress, CancellationToken ct, TimeSpan? duration = null, TimeSpan? startPosition = null)
    {
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("Playback has already started.");
        do
        {
            startPosition = await RunSessionAsync(provider, tv, video, mode, progress, ct, duration, startPosition);
        }
        while (startPosition.HasValue);
    }

    // A continuous stream has no byte or time seek. A verified, broken stream
    // can start a fresh encoder at its last reported absolute movie position.
    // Dispose the old encoder and listener before starting the next one.
    private async Task<TimeSpan?> RunSessionAsync(IReceiverProvider provider, Receiver tv, Video video, PlaybackMode mode,
        IProgress<string> progress, CancellationToken ct, TimeSpan? duration, TimeSpan? startPosition)
    {
        // Opening large files, starting the server and launching helpers can all involve
        // synchronous work. Keep the UI available for cancellation during startup.
        await using var player = await Task.Run(() => Playback.StartAsync(provider, tv, video, mode, progress, ct,
            duration, startPosition, ServerStarted), ct);
        await gate.WaitAsync(CancellationToken.None);
        try { active = player; }
        finally { gate.Release(); }
        try
        {
            return await MonitorAsync(player, tv.Kind, video, ct);
        }
        finally
        {
            await gate.WaitAsync(CancellationToken.None);
            try
            {
                active = null;
                if (ct.IsCancellationRequested)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await player.Session.StopAsync(timeout.Token); }
                    catch (Exception) { Warning?.Invoke("The receiver didn’t confirm Stop. Check the TV if video is still playing."); }
                }
            }
            finally { gate.Release(); }
        }
    }

    public async Task ControlAsync(Func<IPlaybackSession, CancellationToken, Task> action, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (active != null) await action(active.Session, ct);
        }
        finally { gate.Release(); }
    }

    // Occasional recovered packets are normal even in a smooth 4K session.
    // Require a material fraction of repeated traffic before prompting a mode change.
    internal static bool HasSignificantLoss(TransferSample? sample) =>
        sample is { Timeouts: >= 3, BytesOut: > 0 } && sample.Retransmitted >= sample.BytesOut * 0.005;

    private async Task<TimeSpan?> MonitorAsync(Playback player, ReceiverKind kind, Video video, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var observedPlayback = false;
        int failures = 0;
        string? startupWarning = null;
        bool networkWarning = false;
        bool confirmStop = false;
        long liveBytes = 0;
        TimeSpan liveProgress = TimeSpan.Zero;
        TimeSpan? duration = player.Source.Duration + player.StreamOffset;
        TimeSpan? lastPosition = null;
        var movement = new PlaybackClock();
        long recoveryAttempt = 0;
        Updated?.Invoke(new(new(PlaybackState.Buffering, Duration: duration), player.BytesSent,
            player.WaitingForRequest, player.PreparedThrough)
        {
            DownloadInfo = player.DownloadInfo,
            IsLive = player.Source.IsLive,
            CaptureFps = player.Capture?.FramesPerSecond,
            CaptureEncoder = player.Capture?.Encoder,
            VideoKbps = player.VideoKbps
        });
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            await player.CheckHealthAsync();
            if (player.Source.IsLive && player.BytesSent is > 0 and var sent)
            {
                if (sent != liveBytes)
                {
                    liveProgress = clock.Elapsed;
                    liveBytes = sent;
                }
                else if (clock.Elapsed - liveProgress >= TimeSpan.FromSeconds(30))
                    throw new IOException("Sharing ended because the receiver stopped reading the live stream.");
            }
            if (!observedPlayback && player.BytesSent == 0 && clock.Elapsed >= FirstRequestGrace)
                throw new IOException("No video transfer started in 30 seconds. Check the TV connection or access prompt.");
            if (startupWarning == WaitingForTransfer && player.BytesSent > 0)
            {
                WarningResolved?.Invoke(WaitingForTransfer);
                startupWarning = null;
            }
            if (startupWarning == null && !observedPlayback && player.BytesSent == 0 && clock.Elapsed.TotalSeconds > 10)
            {
                startupWarning = WaitingForTransfer;
                Warning?.Invoke(startupWarning);
            }

            PlaybackStatus status;
            try
            {
                await gate.WaitAsync(ct);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    status = await player.Session.GetStatusAsync(timeout.Token);
                }
                finally { gate.Release(); }
                if (failures >= 2) WarningResolved?.Invoke(NoStatus);
                failures = 0;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                Sampled?.Invoke(null, player.BytesSent, player.SampleTransfer());
                // A renderer may stream successfully but not implement status polling.
                if (++failures == 2) Warning?.Invoke(NoStatus);
                // PeriodicTimer coalesces missed ticks. Leave breathing room on
                // a congested link instead of immediately polling again.
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(3, failures) * 500), ct);
                continue;
            }

            var sample = player.SampleTransfer();
            Sampled?.Invoke(status, player.BytesSent, sample);
            if (!networkWarning && HasSignificantLoss(sample))
            {
                networkWarning = true;
                Warning?.Invoke(player.VideoKbps.HasValue
                    ? "The connection is dropping packets. Adaptive 4K adjusts compression to keep the picture moving."
                    : player.Source.IsProgressive || kind != ReceiverKind.Dlna || (video.Link != null && !video.IsYouTubePage)
                        ? "The video connection is losing data. Check the wireless signal at the TV and PC."
                        : "The connection is dropping packets. For 4K over Wi-Fi, try Adaptive 4K with NVIDIA graphics.");
            }
            var update = new PlayerUpdate(status, player.BytesSent, player.WaitingForRequest, player.PreparedThrough)
            {
                IsLive = player.Source.IsLive,
                CaptureFps = player.Capture?.FramesPerSecond,
                CaptureEncoder = player.Capture?.Encoder,
                VideoKbps = player.VideoKbps
            };
            var starting = update.IsStarting;
            // Check the raw receiver clock before adding the bookmark. A zero
            // timestamp from a loading VIDAA must not look like playback progress.
            if (player.Source.IsProgressive)
            {
                var elapsed = status.Position;
                var absolute = elapsed <= TimeSpan.MaxValue - player.StreamOffset ? elapsed + player.StreamOffset : null;
                update = update with
                {
                    Status = status with
                    {
                        State = starting ? PlaybackState.Buffering : status.State,
                        Position = starting ? null : absolute,
                        Duration = duration
                    }
                };
            }
            if (!starting && status.State is PlaybackState.Playing or PlaybackState.Paused)
            {
                if (startupWarning != null)
                {
                    WarningResolved?.Invoke(startupWarning);
                    startupWarning = null;
                }
                observedPlayback = true;
                duration = update.Status.Duration ?? duration;
                lastPosition = update.Status.Position ?? lastPosition;
            }
            if (startupWarning == null && !observedPlayback && starting && clock.Elapsed.TotalSeconds > 12)
            {
                startupWarning = WaitingForPlayback;
                Warning?.Invoke(startupWarning);
            }
            if (status.State == PlaybackState.Error)
                throw new IOException(player.Source.IsLive ? "The receiver couldn’t play the live screen stream."
                    : player.Source.IsProgressive
                    ? "The TV rejected the stream. Try Smaller MP4 for a seekable copy."
                    : status.Message ?? "The TV rejected this video. Try compatible MP4 mode.");
            // Some DLNA players briefly enter STOPPED during a seek. Keep the
            // URL alive for one more poll so a range request can still succeed.
            if (kind == ReceiverKind.Dlna && observedPlayback && status.State == PlaybackState.Stopped && !confirmStop)
            {
                confirmStop = true;
                continue;
            }
            confirmStop = false;
            if (status.State is PlaybackState.Stopped or PlaybackState.Ended)
            {
                // Some TVs remain STOPPED until the first few seconds have been buffered.
                if (observedPlayback || (status.State == PlaybackState.Ended &&
                    (player.BytesSent is > 0 || status.Message != null)))
                {
                    // Hisense often reports STOPPED at EOF. A replacement track or
                    // an unexpected stop halfway through should retain the bookmark.
                    Completed = status.Message == null &&
                        (duration is { } total && lastPosition is { } position
                            ? (total - position).Duration() <= TimeSpan.FromSeconds(4)
                            : status.State == PlaybackState.Ended);
                    return null;
                }
                if (clock.Elapsed < (kind == ReceiverKind.Dlna && player.BytesSent == 0
                    ? FirstRequestGrace : TimeSpan.FromSeconds(8))) continue;
                throw new IOException(player.WaitingForRequest
                    ? "The TV couldn’t reach this PC. Check the network and Windows Firewall in Setup."
                    : player.Source.IsLive ? "The receiver stopped before screen sharing began."
                    : player.Source.IsProgressive ? "The TV stopped before playback began. Try Smaller MP4 instead."
                    : "The TV stopped before playback began. Try compatible MP4 mode or another receiver.");
            }
            // Some live renderers report the same position throughout a stream.
            // Monitor delivery above instead of treating that as a movie stall.
            var frozen = !player.Source.IsLive && movement.Observe(status, clock.Elapsed);
            if (frozen && !starting)
            {
                update = update with { IsStalled = true, Status = update.Status with { State = PlaybackState.Buffering } };
                long interrupted = player.InterruptedTransfer;
                if (interrupted > recoveryAttempt && player.Session is IPlaybackRecovery recovery &&
                    movement.Stationary >= TimeSpan.FromSeconds(10) && status.Position is { } stalled)
                {
                    recoveryAttempt = interrupted;
                    if (!player.Source.IsProgressive)
                        await TryRefreshAsync(player, recovery, interrupted, stalled, ct);
                    else if (kind == ReceiverKind.Dlna && video.FilePath != null &&
                        update.Status.Position is { } position &&
                        (duration == null || duration - position > TimeSpan.FromSeconds(4)) &&
                        await TryStopStalledStreamAsync(player, recovery, interrupted, stalled, ct))
                    {
                        Updated?.Invoke(update with { IsStalled = false, BytesSent = 0, WaitingForRequest = true });
                        return position;
                    }
                }
            }
            Updated?.Invoke(update);
        }
        return null;
    }

    private async Task<bool> TryStopStalledStreamAsync(Playback player, IPlaybackRecovery recovery, long interrupted,
        TimeSpan position, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            // Verify directly before Stop. No automatic replay for a paused,
            // replaced or unidentifiable track, or if the TV already reconnected.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            return player.InterruptedTransfer == interrupted && await recovery.TryStopStreamAsync(position,
                () => player.InterruptedTransfer == interrupted, timeout.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Warning?.Invoke("Couldn’t verify a reconnect. Stop and resume from the saved position.");
            return false;
        }
        finally { gate.Release(); }
    }

    private async Task TryRefreshAsync(Playback player, IPlaybackRecovery recovery, long interrupted,
        TimeSpan position, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (player.InterruptedTransfer != interrupted) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            await recovery.TryRefreshAsync(position, timeout.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Warning?.Invoke("The TV lost the video connection. Stop and resume to reconnect at the saved position.");
        }
        finally { gate.Release(); }
    }
}
