using System.Net;

namespace Vesper.Core;

public enum ReceiverKind { Dlna, Cast }

public readonly record struct ReceiverId(ReceiverKind Kind, IPAddress Address);

public sealed record ReceiverService(Uri Endpoint, string ServiceType);

public sealed record Receiver(string Name, IPAddress Address, ReceiverKind Kind, Uri Endpoint, string? ServiceType = null,
    ReceiverService? ConnectionManager = null, ReceiverService? RenderingControl = null)
{
    public ReceiverId Id => new(Kind, Address);
}

public sealed record MediaSource(Uri Url, string Title, string ContentType, long? Length = null,
    TimeSpan? Duration = null, bool IsProgressive = false, bool IsLive = false);

public enum PlaybackState { Unknown, Buffering, Playing, Paused, Stopped, Ended, Error }

public sealed record PlaybackStatus(PlaybackState State, TimeSpan? Position = null, TimeSpan? Duration = null, string? Message = null);

public interface IReceiverProvider
{
    ReceiverKind Kind { get; }
    Task DiscoverAsync(Action<Receiver> found, CancellationToken ct);
    Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct);
    Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct);
}

/// <summary>Resolves the MPEG transport stream MIME type accepted by this receiver.</summary>
public interface ITransportStreamProvider
{
    Task<string> GetTransportStreamTypeAsync(Receiver receiver, CancellationToken ct);
}

public interface IPlaybackSession : IAsyncDisposable
{
    Task PauseAsync(CancellationToken ct);
    Task ResumeAsync(CancellationToken ct);
    Task SeekAsync(TimeSpan position, CancellationToken ct);
    Task StopAsync(CancellationToken ct);
    Task<PlaybackStatus> GetStatusAsync(CancellationToken ct);
}

/// <summary>Optional local-file recovery, only if the same playing track and time can be verified.</summary>
public interface IPlaybackRecovery
{
    Task<bool> IsStillPlayingAsync(TimeSpan stalledPosition, CancellationToken ct);
    Task<bool> TryStopStreamAsync(TimeSpan stalledPosition, Func<bool> stillInterrupted, CancellationToken ct);
    Task<bool> TryRefreshAsync(TimeSpan stalledPosition, CancellationToken ct);
}
