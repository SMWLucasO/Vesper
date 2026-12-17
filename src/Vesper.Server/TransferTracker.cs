using System.Net.Sockets;

namespace Vesper.Server;

/// <summary>One snapshot of the newest video GET. The HTTP range and TCP counters have different scopes.</summary>
public sealed record MediaTransfer(long Id, long Offset, long? Length, TransferSample? Socket,
    bool Interrupted, int? MaxRetrySeconds)
{
    /// <summary>Zero when Windows accepted the video flow, a Win32 error on refusal, or null if pending or unavailable.</summary>
    public int? VideoQosResult { get; init; }
}

/// <summary>Each GET owns its outcome. An old request ending after a seek cannot interrupt its replacement.</summary>
internal sealed class TransferTracker
{
    private readonly Lock _gate = new();
    private volatile Transfer? _latest;

    public Transfer? Latest => _latest;

    public long InterruptedTransfer
    {
        get
        {
            // A seek must not replace the request between picking the latest
            // transfer and checking whether it needs recovery.
            lock (_gate)
                return _latest is { Interrupted: true } transfer ? transfer.Id : 0;
        }
    }

    public Transfer Begin(long offset, long? length, Socket? socket, int? retry, VideoQos? qos, AdaptiveDelivery? adaptive)
    {
        // Assign and publish the ID together, even for simultaneous range requests.
        lock (_gate)
        {
            long id = (_latest?.Id ?? 0) + 1;
            return _latest = new Transfer(id, offset, length, socket, retry, qos, adaptive);
        }
    }

    // The response handler marks a successful EOF. All early exits, including
    // a failed header write, are interruptions. Kestrel still owns the socket.
    internal sealed class Transfer(long id, long offset, long? length, Socket? socket,
        int? maxRetrySeconds, VideoQos? qos, AdaptiveDelivery? adaptive) : IDisposable
    {
        private bool _completed;
        private volatile bool _interrupted;

        public long Id => id;
        public bool Interrupted => _interrupted;
        public int? VideoKbps => adaptive?.VideoKbps;
        public TransferSample? Sample() => TransferSample.Read(socket);
        public MediaTransfer Snapshot() => new(id, offset, length, Sample(), Interrupted, maxRetrySeconds)
            { VideoQosResult = qos?.Result };

        public void Complete() => _completed = true;
        public void Dispose() => _interrupted = !_completed;
    }
}
