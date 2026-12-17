using System.Net;
using Vesper.Core;

namespace Vesper.Tests;

internal sealed class FakeTv : IReceiverProvider, IPlaybackSession, ITransportStreamProvider
{
    public ReceiverKind Kind => ReceiverKind.Dlna;
    public Receiver Device { get; } = new("Test", IPAddress.Loopback, ReceiverKind.Dlna, new Uri("http://127.0.0.1/"));
    public MediaSource? Source { get; private set; }
    public bool Disposed { get; private set; }
    public bool Fail { get; set; }
    public bool FailSeek { get; set; }
    public bool FailCleanup { get; set; }
    public bool ReadMedia { get; set; }
    public Action? OnAccepted { get; set; }
    public bool FailNextStatus { get; set; }
    public string TransportType { get; set; } = "video/mp2t";
    public int TransportQueries { get; private set; }
    public Task<string> GetTransportStreamTypeAsync(Receiver receiver, CancellationToken ct)
    {
        TransportQueries++;
        return Task.FromResult(TransportType);
    }
    public Queue<PlaybackStatus> Reports { get; set; } = new();
    public List<TimeSpan> Seeks { get; } = [];
    public async Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct)
    {
        if (Fail) throw new IOException("Device busy.");
        Source = source;
        if (ReadMedia)
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            await http.GetByteArrayAsync(source.Url, ct);
        }
        OnAccepted?.Invoke();
        return this;
    }
    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return FailCleanup ? ValueTask.FromException(new IOException("Connection lost.")) : ValueTask.CompletedTask;
    }
    public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) => throw new NotSupportedException();
    public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) => throw new NotSupportedException();
    public int PauseCount { get; private set; }
    public int StopCount { get; private set; }
    public Task PauseAsync(CancellationToken ct) { PauseCount++; return Task.CompletedTask; }
    public Task ResumeAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task SeekAsync(TimeSpan position, CancellationToken ct)
    {
        Seeks.Add(position);
        if (FailSeek) throw new TimeoutException();
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        StopCount++;
        return FailCleanup ? Task.FromException(new IOException("Stop failed.")) : Task.CompletedTask;
    }
    public Task<PlaybackStatus> GetStatusAsync(CancellationToken ct)
    {
        if (!FailNextStatus) return Task.FromResult(Reports.Dequeue());
        FailNextStatus = false;
        throw new HttpRequestException("Temporary network interruption.");
    }
}
