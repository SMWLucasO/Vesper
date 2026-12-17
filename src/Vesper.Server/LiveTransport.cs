using System.Runtime.ExceptionServices;

namespace Vesper.Server;

/// <summary>One FFmpeg MPEG-TS pipe and independent, non-blocking cursors for DLNA media GETs.</summary>
public sealed class LiveTransport
{
    private const int Packet = TransportContinuity.PacketSize;
    private const int Capacity = 21_000; // Under 4 MiB including the timestamps.
    private static readonly TimeSpan MaxAge = TimeSpan.FromMilliseconds(500);
    private readonly byte[] _ring = new byte[Capacity * Packet];
    private readonly long[] _arrival = new long[Capacity];
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? _changed;
    private long _end, _start = -1; // Absolute packet numbers, independent of ring wrap.
    private bool _completed, _pumping;
    private ExceptionDispatchInfo? _failure;

    public LiveTransport() : this(TimeProvider.System) { }
    internal LiveTransport(TimeProvider clock) => _clock = clock;

    /// <summary>True once this encoder has published a video random access point and its program tables.</summary>
    public bool HasData { get { lock (_gate) return _start >= 0; } }

    /// <summary>Drain a single encoder attempt. The caller owns the stream and calls Complete after its final attempt.</summary>
    public async Task PumpAsync(Stream input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            if (_completed || _pumping) throw new InvalidOperationException("The live video pipe is already open or finished.");
            _pumping = true;
        }
        try
        {
            var scan = new KeyframeScanner();
            var buffer = new byte[Packet * 174]; // Up to 32 KiB. A pipe read can split any TS packet.
            int pending = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = await input.ReadAsync(buffer.AsMemory(pending), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    if (pending != 0) throw new InvalidDataException("Screen capture ended with an incomplete MPEG-TS packet.");
                    return;
                }
                int total = pending + read;
                pending = total % Packet;
                int whole = total - pending;
                if (whole == 0) continue;
                if (!Publish(buffer.AsSpan(0, whole), scan)) return;
                buffer.AsSpan(whole, pending).CopyTo(buffer);
            }
        }
        finally { lock (_gate) _pumping = false; }
    }

    public async Task WaitForBufferAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        lock (_gate)
        {
            _failure?.Throw();
            if (_start < 0) throw new IOException("Screen capture ended before producing a playable frame.");
        }
    }

    public void Complete(Exception? error = null)
    {
        lock (_gate)
        {
            if (_completed) return;
            _completed = true;
            if (error != null) _failure = ExceptionDispatchInfo.Capture(error);
            _ready.TrySetResult();
            _changed?.TrySetResult();
        }
    }

    private bool Publish(ReadOnlySpan<byte> data, KeyframeScanner scan)
    {
        lock (_gate)
        {
            if (_completed) return false;
            long start = _start;
            for (int i = 0; i < data.Length; i += Packet)
                if (scan.IsVideoKeyframe(data.Slice(i, Packet), _end + i / Packet)) start = scan.Tables;

            var now = _clock.GetTimestamp();
            while (!data.IsEmpty)
            {
                int offset = (int)(_end % Capacity);
                int count = Math.Min(data.Length / Packet, Capacity - offset);
                data[..(count * Packet)].CopyTo(_ring.AsSpan(offset * Packet));
                _arrival.AsSpan(offset, count).Fill(now);
                _end += count;
                data = data[(count * Packet)..];
            }
            _start = start;
            if (start >= 0) _ready.TrySetResult();
            _changed?.TrySetResult();
            _changed = null;
            return true;
        }
    }

    // A GET only holds the lock for a bounded copy into its own HTTP output buffer.
    // Once a reader falls behind, rejoin at a complete access point instead of sending stale packets.
    internal async ValueTask<(long Next, int Bytes)> ReadAsync(long cursor, Memory<byte> output, CancellationToken ct)
    {
        if (output.Length < Packet) throw new ArgumentException("Output must fit one TS packet.", nameof(output));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Task changed;
            lock (_gate)
            {
                if (cursor < _end)
                {
                    long now = _clock.GetTimestamp();
                    if (!Available(cursor, now)) cursor = _start;
                    if (Available(cursor, now))
                    {
                        int offset = (int)(cursor % Capacity);
                        int count = (int)Math.Min(_end - cursor, Math.Min(output.Length / Packet, Capacity - offset));
                        _ring.AsMemory(offset * Packet, count * Packet).CopyTo(output);
                        return (cursor + count, count * Packet);
                    }
                }
                if (_completed)
                {
                    _failure?.Throw();
                    return (cursor, 0);
                }
                _changed ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                changed = _changed.Task;
            }
            await changed.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private bool Available(long index, long now) =>
        index >= 0 && _end - index <= Capacity && _clock.GetElapsedTime(_arrival[index % Capacity], now) <= MaxAge;

    // FFmpeg emits a PAT, then a PMT, before every independent picture. Its audio
    // packets can also set the random access bit, so verify the PES video stream id.
    private sealed class KeyframeScanner
    {
        public long Tables { get; private set; }
        private int _mapPid = -1;
        private bool _mapped;

        public bool IsVideoKeyframe(ReadOnlySpan<byte> packet, long index)
        {
            if (packet[0] != 0x47 || (packet[1] & 0x80) != 0 || (packet[3] & 0x30) == 0)
                throw new InvalidDataException("Invalid MPEG-TS data from screen capture.");
            if ((packet[1] & 0x40) == 0 || (packet[3] & 0x10) == 0) return false;
            bool adapted = (packet[3] & 0x20) != 0;
            int offset = adapted ? 5 + packet[4] : 4;
            if (offset >= Packet) throw new InvalidDataException("Invalid MPEG-TS adaptation field.");
            int pid = ((packet[1] & 31) << 8) | packet[2];
            var payload = packet[offset..];
            if (pid == 0 || pid == _mapPid)
            {
                // FFmpeg uses a single program. Skip the PSI pointer and read its PMT PID from the PAT.
                int section = 1 + payload[0];
                if (section + 12 > payload.Length) return false;
                if (pid == 0 && payload[section] == 0)
                {
                    Tables = index;
                    _mapPid = ((payload[section + 10] & 31) << 8) | payload[section + 11];
                    _mapped = false;
                }
                else if (pid == _mapPid && payload[section] == 2) _mapped = true;
                return false;
            }
            if (!_mapped || payload.Length < 4 || payload[0] != 0 || payload[1] != 0 ||
                payload[2] != 1 || (payload[3] & 0xf0) != 0xe0) return false;
            _mapped = false;
            return adapted && packet[4] > 0 && (packet[5] & 0x40) != 0;
        }
    }
}
