using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Vesper.Core;

namespace Vesper.Player;

/// <summary>Searches each protocol independently. Reports distinct receivers from worker threads.</summary>
public sealed class ReceiverDiscovery(IReadOnlyList<IReceiverProvider> providers)
{
    public async Task<int> ScanAsync(IPAddress? manual, ReceiverId? preferred, Action<Receiver> report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var found = new ConcurrentDictionary<ReceiverId, Receiver>();
        void ReportOnce(Receiver receiver)
        {
            if (!ct.IsCancellationRequested && found.TryAdd(receiver.Id, receiver))
                report(receiver);
        }

        // Adapters may perform synchronous interface enumeration before their first await.
        Task Query(IReceiverProvider provider, IPAddress? address) =>
            Task.Run(() => QueryAsync(provider, address, ReportOnce, ct), ct);

        var searches = providers.Select(provider => Query(provider, manual)).ToList();
        // Wi-Fi multicast can miss a sleeping TV. Verify the last local DLNA address
        // alongside discovery, but never probe an unrelated TV during a manual lookup.
        if (manual is null && preferred is { Kind: ReceiverKind.Dlna } last &&
            Network.TryParseLocal(last.Address.ToString(), out var saved) &&
            providers.FirstOrDefault(p => p.Kind == ReceiverKind.Dlna) is { } dlna)
            searches.Add(Query(dlna, saved));

        await Task.WhenAll(searches).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return found.Count;
    }

    private static async Task QueryAsync(IReceiverProvider provider, IPAddress? address,
        Action<Receiver> report, CancellationToken ct)
    {
        try
        {
            if (address is null)
                await provider.DiscoverAsync(report, ct).ConfigureAwait(false);
            else if (await provider.FindAsync(address, ct).ConfigureAwait(false) is { } receiver)
                report(receiver);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A protocol-specific timeout does not invalidate other providers' results.
        }
        catch (Exception ex) when (ex is IOException or SocketException or NetworkInformationException)
        {
            // An unavailable interface or protocol is a normal discovery miss.
        }
    }
}
