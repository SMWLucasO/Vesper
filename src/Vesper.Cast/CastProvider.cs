using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Vesper.Core;

namespace Vesper.Cast;

public sealed class CastProvider : IReceiverProvider
{
    internal const int DefaultPort = 8009;
    public ReceiverKind Kind => ReceiverKind.Cast;

    internal static bool IsLocal(IPAddress address) => address.GetAddressBytes() is
        [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] or
        [169, 254, _, _] or [127, _, _, _];

    internal static Receiver Device(IPAddress address, int port, string? name = null) =>
        new(name ?? $"Google Cast ({address})", address, ReceiverKind.Cast, new Uri($"cast://{address}:{port}"));

    public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) =>
        CastDiscovery.DiscoverAsync(found, ct);

    public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) =>
        ProbeAsync(address, DefaultPort, ct);

    internal static async Task<Receiver?> ProbeAsync(IPAddress address, int port, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsLocal(address)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await using var channel = await CastChannel.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);
            var response = await CastSession.GetReceiverStatusAsync(channel, timeout.Token).ConfigureAwait(false);
            return response.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object
                ? Device(address, port) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException
            or InvalidOperationException or JsonException or KeyNotFoundException)
        { return null; }
    }

    public async Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct)
    {
        if (receiver.Kind != Kind)
            throw new ArgumentException("Select a Google Cast receiver.", nameof(receiver));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        CastChannel? channel = null;
        try
        {
            channel = await CastChannel.ConnectAsync(receiver.Address, receiver.Endpoint.Port, timeout.Token).ConfigureAwait(false);
            return await CastSession.StartAsync(channel, source, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (channel is not null) await channel.DisposeAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (ex is OperationCanceledException)
                throw new TimeoutException("Google Cast timed out. Check that the TV can reach this PC and the internet.", ex);
            throw;
        }
    }
}
