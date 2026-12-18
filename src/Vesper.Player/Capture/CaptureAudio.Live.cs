using System.Diagnostics;

namespace Vesper.Player;

internal static partial class CaptureAudio
{
    internal delegate Task CaptureProcess(uint pid, WritePcm write, CancellationToken token);

    internal static Task PumpToEncoderAsync(CaptureTarget target, Stream input, CancellationToken ct)
    {
        if (target.AudioScope == CaptureAudioScope.ExtendedDisplay)
        {
            // Never pass the monitor's zero PID to WASAPI, even without the live UI.
            var control = target.LiveAudio ?? new LiveAudio(target.IncludeAudio);
            return PumpDisplayAsync(control, input, () => DisplayAudioSelection.Read(target),
                (pid, write, token) => PumpAsync(pid, write, token, null), target.Volume, ct, routeOutput: true);
        }

        return target.LiveAudio is { } live
            ? PumpLiveAsync(live, input, (write, token) => PumpAsync(target.ProcessId, write, token, target.Volume), ct)
            : PumpAsync(target.ProcessId, input, ct, target.Volume);
    }

    private const int IntervalMs = 10;
    private const int BlockBytes = FramesPerSecond * FrameBytes * IntervalMs / 1000;

    private interface IAudioFeed : IAsyncDisposable
    {
        bool Read(Span<byte> destination);
    }

    internal static Task PumpLiveAsync(LiveAudio control, Stream input,
        Func<WritePcm, CancellationToken, Task> capture, CancellationToken ct) =>
        RunClockAsync(control, input, request => new AudioTrack(capture, control, request, ct), ct);

    internal static Task PumpDisplayAsync(LiveAudio control, Stream input, Func<DisplayAudioSelection> select,
        CaptureProcess capture, CaptureVolume volume, CancellationToken ct, bool routeOutput = false) =>
        RunClockAsync(control, input, request => new DisplayMix(select, capture, volume, control, request, ct, routeOutput), ct);

    // One writer clocks FFmpeg even with no eligible apps. Switching apps never
    // starts a new encoder or changes the timestamps of the stereo track.
    private static async Task RunClockAsync(LiveAudio control, Stream input,
        Func<LiveAudio.Request, IAudioFeed> open, CancellationToken ct)
    {
        var block = new byte[BlockBytes];
        var clock = Stopwatch.StartNew();
        long next = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var request = control.Current;
            await using var feed = request.Enabled ? open(request) : null;
            while (ReferenceEquals(control.Current, request))
            {
                ct.ThrowIfCancellationRequested();
                if (feed == null) Array.Clear(block);
                else if (!feed.Read(block))
                {
                    control.Fail(request);
                    break;
                }
                if (!ReferenceEquals(control.Current, request)) break;
                await input.WriteAsync(block, ct).ConfigureAwait(false);
                // Bound catch-up after a blocked pipe without accumulating timer drift.
                long now = clock.ElapsedMilliseconds;
                next = Math.Max(next + IntervalMs, now - 100);
                if (next > now) await Task.Delay((int)(next - now), ct).ConfigureAwait(false);
            }
        }
    }

    private sealed class AudioTrack : IAudioFeed
    {
        private readonly AudioBuffer buffer = new(BlockBytes * 12);
        private readonly CancellationTokenSource stop;
        private readonly Task producer;

        internal AudioTrack(Func<WritePcm, CancellationToken, Task> capture, LiveAudio control,
            LiveAudio.Request request, CancellationToken ct)
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            producer = capture(QueuePacket, stop.Token);

            ValueTask QueuePacket(ReadOnlyMemory<byte> packet, CancellationToken token)
            {
                // A slow encoder can block the writer. Stop the loopback client on the
                // capture thread too, without waiting for the pipe to drain.
                if (!ReferenceEquals(control.Current, request)) throw new OperationCanceledException();
                return buffer.Write(packet, token);
            }
        }

        public bool Ended => producer.IsCompleted;

        public bool Read(Span<byte> destination)
        {
            if (Ended) return false;
            buffer.Read(destination);
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            stop.Dispose();
        }
    }

    // One short PCM queue per unmute. The encoder never blocks the capture thread.
    private sealed class AudioBuffer(int capacity)
    {
        private readonly byte[] samples = new byte[capacity];
        private int head, count;

        internal ValueTask Write(ReadOnlyMemory<byte> packet, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (samples)
            {
                var data = packet.Span;
                if (data.Length > capacity) data = data[^capacity..];
                int tail = (head + count) % capacity;
                int first = Math.Min(capacity - tail, data.Length);
                data[..first].CopyTo(samples.AsSpan(tail));
                data[first..].CopyTo(samples);
                int overflow = Math.Max(0, count + data.Length - capacity);
                head = (head + overflow) % capacity;
                count += data.Length - overflow;
            }
            return ValueTask.CompletedTask;
        }

        internal void Read(Span<byte> destination)
        {
            lock (samples)
            {
                int length = Math.Min(destination.Length, count);
                int first = Math.Min(capacity - head, length);
                samples.AsSpan(head, first).CopyTo(destination);
                samples.AsSpan(0, length - first).CopyTo(destination[first..]);
                destination[length..].Clear();
                head = (head + length) % capacity;
                count -= length;
            }
        }
    }
}
