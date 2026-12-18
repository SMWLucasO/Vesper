using System.Runtime.InteropServices;

namespace Vesper.Player;

internal static partial class CaptureAudio
{
    /// <summary>Track window moves off the audio thread. Only the watcher owns the tracks.</summary>
    private sealed class DisplayMix : IAudioFeed
    {
        private readonly CancellationTokenSource stop;
        private readonly Task watcher;
        private readonly CaptureVolume volume;
        private readonly Limiter limiter = new();
        private readonly int[] sum = new int[BlockBytes / sizeof(short)];
        private volatile AudioTrack[] active = [];

        internal DisplayMix(Func<DisplayAudioSelection> select, CaptureProcess capture, CaptureVolume volume,
            LiveAudio control, LiveAudio.Request request, CancellationToken ct, bool routeOutput)
        {
            this.volume = volume;
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            watcher = Task.Run(() => WatchAsync(select, capture, control, request, stop.Token, routeOutput));
        }

        private async Task WatchAsync(Func<DisplayAudioSelection> select, CaptureProcess capture,
            LiveAudio control, LiveAudio.Request request, CancellationToken ct, bool routeOutput)
        {
            using var router = routeOutput ? DisplayAudioRouter.TryOpen() : null;
            var tracks = new Dictionary<uint, AudioTrack>();
            try
            {
                while (ReferenceEquals(control.Current, request))
                {
                    ct.ThrowIfCancellationRequested();
                    var selection = select();
                    ct.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(control.Current, request)) break;
                    if (selection.Roots.Contains(0u))
                        throw new InvalidOperationException("Screen audio requires a specific application.");

                    // Detach moved windows before Windows switches their output back.
                    if (router != null && tracks.Keys.Any(pid => !selection.Roots.Contains(pid)))
                        active = tracks.Where(t => selection.Roots.Contains(t.Key)).Select(t => t.Value).ToArray();

                    var (roots, state) = router?.Update(selection) ?? (selection.Roots, selection.State);
                    var removed = tracks.Keys.Except(roots).ToArray();
                    if (removed.Length > 0)
                    {
                        // Publish the narrower set before waiting for a native client to stop.
                        active = tracks.Where(t => roots.Contains(t.Key)).Select(t => t.Value).ToArray();
                        foreach (uint pid in removed)
                        {
                            var previous = tracks[pid];
                            tracks.Remove(pid);
                            await previous.DisposeAsync().ConfigureAwait(false);
                        }
                    }
                    foreach (uint pid in roots)
                    {
                        if (tracks.ContainsKey(pid)) continue;
                        ct.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(control.Current, request)) return;
                        tracks.Add(pid, new AudioTrack((write, token) => capture(pid, write, token), control, request, ct));
                    }
                    if (active.Length != tracks.Count) active = tracks.Values.ToArray();
                    request.DisplayState = active.Any(t => t.Ended) ? DisplayAudioState.Unavailable : state;
                    await Task.Delay(200, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                active = [];
                foreach (var track in tracks.Values) await track.DisposeAsync().ConfigureAwait(false);
            }
        }

        public bool Read(Span<byte> destination)
        {
            if (watcher.IsCompleted) return false;
            var tracks = active;
            var stereo = MemoryMarshal.Cast<byte, short>(destination);
            if (tracks.Length == 0)
            {
                destination.Clear();
                return true;
            }

            Array.Clear(sum);
            foreach (var track in tracks)
            {
                // App exit can end WASAPI before its window disappears. Keep the
                // other apps audible while the watcher retires this track.
                if (!track.Read(destination)) continue;
                for (int i = 0; i < stereo.Length; i++) sum[i] += stereo[i];
            }

            // Reject queued samples if an app left the screen during this block.
            if (!ReferenceEquals(tracks, active))
            {
                destination.Clear();
                return true;
            }
            limiter.ApplyMix(sum, stereo, volume.BoostDb);
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            stop.Dispose();
        }
    }
}
