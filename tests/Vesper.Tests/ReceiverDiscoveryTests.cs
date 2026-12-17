using System.Collections.Concurrent;
using System.Net;
using Vesper.Core;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class ReceiverDiscoveryTests
{
    private static readonly IPAddress Local = IPAddress.Parse("192.168.1.34");
    private static readonly ReceiverId Saved = new(ReceiverKind.Dlna, Local);

    [Fact]
    public async Task DiscoveryAndDirectProbeReportEachProtocolOnce()
    {
        var dlna = new Provider(ReceiverKind.Dlna);
        var cast = new Provider(ReceiverKind.Cast);
        var discovery = new ReceiverDiscovery([dlna, cast]);
        var reports = new ConcurrentBag<ReceiverId>();

        int count = await discovery.ScanAsync(null, Saved, tv => reports.Add(tv.Id), default);

        Assert.Equal(2, count);
        Assert.Equal(2, reports.Count);
        Assert.Contains(Saved, reports);
        Assert.Contains(new ReceiverId(ReceiverKind.Cast, Local), reports);
        Assert.Equal(Local, dlna.Probed);
        Assert.Null(cast.Probed);
    }

    [Fact]
    public async Task ExplicitLookupNeverScansOrProbesTheSavedAddress()
    {
        var dlna = new Provider(ReceiverKind.Dlna);
        var manual = IPAddress.Parse("10.0.0.4");
        var discovery = new ReceiverDiscovery([dlna]);

        int count = await discovery.ScanAsync(manual, Saved, tv => Assert.Equal(manual, tv.Address), default);

        Assert.Equal(1, count);
        Assert.Equal(manual, dlna.Probed);
        Assert.False(dlna.Scanned);
    }

    [Fact]
    public async Task FailureOfOneProtocolDoesNotHideAnotherOrProbePublicAddresses()
    {
        var dlna = new Provider(ReceiverKind.Dlna) { Offline = true };
        var cast = new Provider(ReceiverKind.Cast);
        var discovery = new ReceiverDiscovery([dlna, cast]);
        var invalid = Saved with { Address = IPAddress.Parse("203.0.113.1") };

        int count = await discovery.ScanAsync(null, invalid, tv => Assert.Equal(ReceiverKind.Cast, tv.Kind), default);

        Assert.Equal(1, count);
        Assert.Null(dlna.Probed);
    }

    [Fact]
    public async Task CancelledSearchDoesNotContactReceivers()
    {
        var provider = new Provider(ReceiverKind.Dlna);
        var discovery = new ReceiverDiscovery([provider]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            discovery.ScanAsync(null, Saved, _ => Assert.Fail("Unexpected callback"), new CancellationToken(true)));
        Assert.False(provider.Scanned);
        Assert.Null(provider.Probed);
    }

    private sealed class Provider(ReceiverKind kind) : IReceiverProvider
    {
        public ReceiverKind Kind => kind;
        public bool Offline { get; init; }
        public bool Scanned { get; private set; }
        public IPAddress? Probed { get; private set; }

        private Receiver Device(IPAddress address) => new("TV", address, Kind, new Uri($"http://{address}/"));

        public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct)
        {
            Scanned = true;
            if (Offline) throw new IOException("Unavailable interface");
            found(Device(Local));
            return Task.CompletedTask;
        }

        public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct)
        {
            Probed = address;
            return Task.FromResult<Receiver?>(Device(address));
        }

        public Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
