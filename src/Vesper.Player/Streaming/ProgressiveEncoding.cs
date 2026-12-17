using System.Net;
using Vesper.Server;

namespace Vesper.Player;

/// <summary>One producer per play request, independent of receiver probes and reconnects.</summary>
internal sealed class ProgressiveEncoding : IAsyncDisposable
{
    private readonly CancellationTokenSource stop;
    private readonly Task worker;
    private long positionUs;
    private readonly SegmentedVideo? segments;
    private readonly LiveTransport? live;
    public CaptureTelemetry? Capture { get; }
    public TimeSpan PreparedThrough => TimeSpan.FromMicroseconds(Interlocked.Read(ref positionUs));

    public ProgressiveEncoding(string path, string folder, TimeSpan startPosition, bool useHls, bool adaptive = false)
    {
        stop = new();
        // Two consecutive delivery gaps near 80 seconds exhausted a 90-second
        // head start on VIDAA. Let continuous readers fill a deeper buffer.
        // Cast chooses HLS segments independently and keeps the shorter window.
        var lead = useHls ? TimeSpan.FromSeconds(90) : adaptive ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(6);
        worker = ProduceAsync(path, folder, startPosition, lead, adaptive);
        segments = new(folder, worker, adaptive);
    }

    public ProgressiveEncoding(CaptureTarget target, string? hlsFolder, IProgress<string> progress, CancellationToken ct)
    {
        // Cancel immediately when Stop is pressed, even during a receiver request.
        stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Capture = new CaptureTelemetry();
        if (hlsFolder == null) live = new LiveTransport();
        worker = MediaTools.CaptureAsync(target, hlsFolder, live, Capture, progress, stop.Token);
        if (hlsFolder != null) segments = new(hlsFolder, worker, live: true);
    }

    public async Task<MediaServer> StartServerAsync(IPAddress receiver, string transportType, bool useHls, CancellationToken ct)
    {
        var local = Network.RouteTo(receiver);
        if (live != null)
        {
            await live.WaitForBufferAsync(ct).ConfigureAwait(false);
            return await MediaServer.StartLiveAsync(live, local, receiver, ct, transportType).ConfigureAwait(false);
        }
        await segments!.WaitForBufferAsync(useHls, ct).ConfigureAwait(false);
        return await MediaServer.StartProgressiveAsync(segments, useHls, local, receiver, ct, transportType).ConfigureAwait(false);
    }

    private async Task ProduceAsync(string path, string folder, TimeSpan startPosition, TimeSpan lead, bool adaptive)
    {
        // Bound time without progress, not the length of the movie. Keep the
        // encoder alive for the entire film, including while the TV is paused.
        var stallLimit = TimeSpan.FromMinutes(2);
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        watchdog.CancelAfter(stallLimit);
        try
        {
            void Progress(long us)
            {
                if (us <= Interlocked.Read(ref positionUs)) return;
                Interlocked.Exchange(ref positionUs, us);
                watchdog.CancelAfter(stallLimit);
            }
            if (adaptive)
                await MediaTools.EncodeAdaptiveAsync(path, folder, Progress, watchdog.Token, startPosition, lead).ConfigureAwait(false);
            else
                await MediaTools.EncodeSegmentsAsync(path, folder, Progress, watchdog.Token, startPosition, lead).ConfigureAwait(false);
            // A failed final playlist replacement can leave a valid-looking
            // event stream that the receiver would otherwise poll indefinitely.
            int variants = adaptive ? SegmentedVideo.AdaptiveRatesKbps.Length : 1;
            for (int i = 0; i < variants; i++)
            {
                string directory = adaptive ? Path.Combine(folder, i.ToString(System.Globalization.CultureInfo.InvariantCulture)) : folder;
                var playlist = Path.Combine(directory, SegmentedVideo.Playlist);
                var last = File.ReadLines(playlist).LastOrDefault(line => !string.IsNullOrWhiteSpace(line));
                if (last?.Trim() != "#EXT-X-ENDLIST")
                    throw new IOException("The encoder couldn’t finish the video playlist. Check the PC’s available disk space.");
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested && watchdog.IsCancellationRequested)
        {
            throw new IOException("Video conversion stopped making progress. Check the source drive or try Direct play.");
        }
    }

    public Task CheckHealthAsync() => worker.IsCompleted ? worker : Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        try
        {
            await stop.CancelAsync();
            await worker;
        }
        // Startup and the playback monitor report failures. Cleanup must still free
        // scratch files and must not hide a prior error or a user-initiated stop.
        catch (Exception) when (worker.IsCanceled || worker.IsFaulted) { }
        finally { stop.Dispose(); }
    }
}
