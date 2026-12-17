using System.Net;
using Vesper.Core;
using Vesper.Player;

/// <summary>Repeat the VIDAA failure on loopback. The renderer closes its GET,
/// plays cached video, then keeps reporting PLAYING with a frozen clock.</summary>
internal sealed class RecoveryBench : IReceiverProvider, IPlaybackSession, IPlaybackRecovery
{
    private static readonly TimeSpan Frozen = TimeSpan.FromSeconds(7);
    private int sessions;
    private int position;
    private int stops;
    private Uri? firstUrl;

    public ReceiverKind Kind => ReceiverKind.Dlna;

    public static async Task CheckAsync(Video video, TimeSpan duration, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        var device = new Receiver("Loopback", IPAddress.Loopback, ReceiverKind.Dlna, new Uri("http://127.0.0.1/"));
        var receiver = new RecoveryBench();
        var offsets = new List<TimeSpan>();
        var start = TimeSpan.FromMinutes(10);
        var recovered = false;
        var controller = new PlaybackController
        {
            ServerStarted = (_, offset) => offsets.Add(offset),
            Updated = update =>
            {
                if (receiver.sessions == 2 && update.Status.Position == start + Frozen + TimeSpan.FromSeconds(1))
                    recovered = true;
            }
        };
        await controller.RunAsync(receiver, device, video, PlaybackMode.LowBandwidth, new Progress<string>(),
            limit.Token, duration, start);
        if (!recovered || receiver.stops != 1 || receiver.sessions != 2 || !offsets.SequenceEqual([start, start + Frozen]))
            throw new InvalidDataException("A broken stream did not recover exactly once at the last confirmed position.");
        Console.WriteLine("Recovered the interrupted DLNA stream at 10:07 after cached playback and a frozen clock.");
    }

    public async Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct)
    {
        if (!source.IsProgressive || ++sessions > 2 || firstUrl == source.Url)
            throw new InvalidDataException("Expected a new progressive stream.");
        firstUrl ??= source.Url;
        position = 0;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, MaxResponseDrainSize = 0 });
        await using var stream = await client.GetStreamAsync(source.Url, ct);
        var packet = new byte[188];
        await stream.ReadExactlyAsync(packet, ct);
        if (packet[0] != 0x47) throw new InvalidDataException("Invalid transport stream after reconnect.");
        // Dispose the client without consuming the rest of the response.
        return this;
    }

    public Task<PlaybackStatus> GetStatusAsync(CancellationToken ct)
    {
        position++;
        if (sessions == 2 && position > 1) return Task.FromResult(new PlaybackStatus(PlaybackState.Stopped));
        return Task.FromResult(new PlaybackStatus(PlaybackState.Playing, TimeSpan.FromSeconds(Math.Min(position, 7))));
    }

    public Task<bool> IsStillPlayingAsync(TimeSpan stalledPosition, CancellationToken ct) =>
        Task.FromResult(sessions == 1 && stalledPosition == Frozen);

    public async Task<bool> TryStopStreamAsync(TimeSpan stalledPosition, Func<bool> stillInterrupted, CancellationToken ct)
    {
        if (!stillInterrupted() || !await IsStillPlayingAsync(stalledPosition, ct)) return false;
        stops++;
        return true;
    }

    public Task<bool> TryRefreshAsync(TimeSpan stalledPosition, CancellationToken ct) => throw new NotSupportedException();
    public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) => throw new NotSupportedException();
    public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) => throw new NotSupportedException();
    public Task PauseAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task ResumeAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => throw new NotSupportedException();
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
