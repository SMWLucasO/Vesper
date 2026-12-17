using System.Diagnostics;
using System.IO;
using Vesper.Core;
using Vesper.Server;

namespace Vesper;

/// <summary>
/// One-shot diagnostics for a physical receiver. No file names, URLs, network
/// addresses or content are logged. Leave no marker to run normally.
/// </summary>
internal sealed class PlaybackTrace : IDisposable
{
    private readonly StreamWriter writer;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Lock gate = new();
    private System.Threading.Timer? sampler;
    private bool closed;

    private PlaybackTrace(StreamWriter writer) => this.writer = writer;

    public static PlaybackTrace? OpenOnce()
    {
        string marker = Path.Combine(AppContext.BaseDirectory, "monitor-next-playback");
        if (!File.Exists(marker)) return null;
        StreamWriter? writer = null;
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, $"playback-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.csv");
            File.Move(marker, path);
            writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
            { AutoFlush = true };
            writer.WriteLine("elapsed_s,state,tv_s,queued_bytes,tcp_sent_bytes,retransmit_bytes,rtt_us,receive_window,timeouts," +
                "flight_bytes,cwnd_bytes,syn_retransmits,receiver_ms,congestion_ms,sender_ms,get_id,offset,length,interrupted,max_retry_s,video_qos_result,video_kbps");
            return new PlaybackTrace(writer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { writer?.Dispose(); } catch (IOException) { }
            return null;
        }
    }

    // Sample the video socket even while the renderer's status request is
    // blocked, including during Play and the initial seek when resuming.
    public void ObserveServer(MediaServer server, TimeSpan offset)
    {
        lock (gate)
        {
            if (closed) return;
            sampler?.Dispose();
            Write("StreamStart", offset, 0, null, null);
            sampler = new System.Threading.Timer(_ =>
            {
                var transfer = server.InspectTransfer();
                Write("Transfer", null, server.BytesSent, transfer?.Socket, transfer, server.VideoKbps);
            }, null, 0, 1000);
        }
    }

    public void Record(PlaybackStatus? status, long? queued, TransferSample? tcp) =>
        Write(status?.State.ToString() ?? "NoReport", status?.Position, queued, tcp, null);

    private void Write(string state, TimeSpan? position, long? queued, TransferSample? tcp, MediaTransfer? transfer, int? videoKbps = null)
    {
        lock (gate)
        {
            if (closed) return;
            try
            {
                writer.WriteLine(FormattableString.Invariant(
                    $"{clock.Elapsed.TotalSeconds:F3},{state},{position?.TotalSeconds:F3},{queued},{tcp?.BytesOut},{tcp?.Retransmitted},{tcp?.RoundTripUs},{tcp?.ReceiveWindow},{tcp?.Timeouts},{tcp?.BytesInFlight},{tcp?.CongestionWindow},{tcp?.SynRetransmits},{tcp?.ReceiveLimitedMs},{tcp?.CongestionLimitedMs},{tcp?.SenderLimitedMs},{transfer?.Id},{transfer?.Offset},{transfer?.Length},{transfer?.Interrupted},{transfer?.MaxRetrySeconds},{transfer?.VideoQosResult},{videoKbps}"));
            }
            catch (IOException) { Dispose(); }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            sampler?.Dispose();
            try { writer.Dispose(); } catch (IOException) { }
        }
    }
}
