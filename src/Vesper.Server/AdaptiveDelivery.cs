namespace Vesper.Server;

/// <summary>One throughput estimator per continuous DLNA GET. The TV only
/// accepts a single MPEG transport stream, so the server chooses its next
/// independent segment, leaving buffered and in-flight media untouched.</summary>
internal sealed class AdaptiveDelivery
{
    private int variant;
    private double? estimatedKbps;
    private int headroom;
    public int Variant => Volatile.Read(ref variant);
    public int VideoKbps => SegmentedVideo.AdaptiveRatesKbps[Variant];

    public void Observe(long bytes, TimeSpan elapsed, TransferSample? before, TransferSample? after)
    {
        if (bytes <= 0 || elapsed <= TimeSpan.Zero) return;
        double milliseconds = elapsed.TotalMilliseconds;
        bool lost = false;
        if (before != null && after != null && after.BytesOut >= before.BytesOut)
        {
            // Use data sent by TCP, excluding repeated bytes. This is a rate
            // estimate, never a count of the frames decoded by the renderer.
            var sent = after.BytesOut - before.BytesOut;
            uint retransmits = unchecked(after.Retransmitted - before.Retransmitted);
            lost = after.Timeouts != before.Timeouts || (sent > 0 && retransmits > sent * 0.02);
            // A paused or full TV might read at playback speed, even when
            // the radio has plenty of capacity. Subtract receive-window waits.
            if (before.ReceiveLimitedMs is uint start && after.ReceiveLimitedMs is uint end)
                milliseconds -= unchecked(end - start);
            if (milliseconds <= 0 || (!lost && milliseconds < elapsed.TotalMilliseconds * 0.2))
                return;
            bytes = sent > retransmits ? (long)(sent - retransmits) : 0;
            // A near-instant flush into an OS buffer provides no evidence of capacity.
            if (!lost && bytes < 64 * 1024 && milliseconds < 200) return;
        }

        double kbps = Math.Min(100_000, bytes * 8d / milliseconds);
        var previous = estimatedKbps ?? kbps;
        // React to a dip faster than a burst. Require enough margin for AAC,
        // TS headers, variable-size keyframes and other users of the network.
        double blended = previous + (kbps - previous) * (kbps < previous ? 0.7 : 0.25);
        estimatedKbps = blended;
        int choice = Variant;
        var rates = SegmentedVideo.AdaptiveRatesKbps;
        if (lost || kbps < rates[choice] * 1.15 || blended < rates[choice] * 1.25)
        {
            headroom = 0;
            if (lost) choice = Math.Max(0, choice - 1);
            while (choice > 0 && Math.Min(blended, kbps) < rates[choice] * 1.25) choice--;
        }
        else if (choice < rates.Length - 1 && Math.Min(blended, kbps) >= rates[choice + 1] * 1.55)
        {
            // Three sustained segments to step up. One slow segment to step down.
            if (++headroom >= 3)
            {
                choice++;
                headroom = 0;
            }
        }
        else headroom = 0;
        Volatile.Write(ref variant, choice);
    }
}

/// <summary>HEVC variants have different numbers of packets per segment.
/// Maintain TS continuity per PID through a splice, without touching payloads,
/// clocks, keyframes, or the encoder's immutable files shared with other GETs.</summary>
internal sealed class TransportContinuity
{
    public const int PacketSize = 188;
    private readonly byte[] counters = new byte[8192];

    public void Rewrite(Span<byte> data)
    {
        if (data.Length % PacketSize != 0) throw new InvalidDataException("Partial MPEG-TS packet.");
        for (int i = 0; i < data.Length; i += PacketSize)
        {
            if (data[i] != 0x47 || (data[i + 3] & 0x30) == 0)
                throw new InvalidDataException("Invalid MPEG-TS packet header.");
            int pid = ((data[i + 1] & 0x1f) << 8) | data[i + 2];
            if (pid == 0x1fff) continue; // Null padding packets have no continuity requirement.
            int flags = data[i + 3] & 0xf0;
            // Adaptation-only packets repeat the previous payload counter.
            int counter = counters[pid];
            if ((flags & 0x10) != 0) counters[pid] = (byte)((counter + 1) & 15);
            else counter = (counter + 15) & 15;
            data[i + 3] = (byte)(flags | counter);
        }
    }
}
