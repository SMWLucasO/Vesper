using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;

namespace Vesper.Cast;

internal sealed class CastChannel : IAsyncDisposable
{
    internal const string Platform = "receiver-0";
    internal const string ReceiverNs = "urn:x-cast:com.google.cast.receiver";
    internal const string MediaNs = "urn:x-cast:com.google.cast.media";
    internal const string ConnectionNs = "urn:x-cast:com.google.cast.tp.connection";
    internal const string HeartbeatNs = "urn:x-cast:com.google.cast.tp.heartbeat";

    private readonly string _sender = $"sender-{Guid.NewGuid():N}";
    private readonly SslStream _stream;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly SemaphoreSlim _request = new(1, 1);
    private readonly Task _tasks;
    // Some receivers broadcast replies. Avoid reusing the short sequence
    // another sender is likely to have in flight on this receiver.
    private int _nextId = Random.Shared.Next(1, 1 << 30);
    private volatile Pending? _pending;
    private volatile Exception? _failure;
    private sealed record Pending(int Id, string Peer, string Namespace, TaskCompletionSource<JsonElement> Response);

    public event Action<string, JsonElement>? MediaStatus;
    public bool IsClosed => _failure is not null;

    private CastChannel(SslStream stream)
    {
        _stream = stream;
        _tasks = Task.WhenAll(RunAsync(ReadAsync), RunAsync(HeartbeatAsync));
    }

    public static async Task<CastChannel> ConnectAsync(IPAddress address, int port, CancellationToken ct)
    {
        if (!CastProvider.IsLocal(address))
            throw new ArgumentException("Choose a local Google Cast receiver.", nameof(address));

        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            await client.ConnectAsync(address, port, ct).ConfigureAwait(false);
            // Cast hardware uses device-issued certificates. This only encrypts
            // the selected LAN socket and does not authenticate the device.
            var tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: false,
                (_, certificate, _, _) => certificate is not null);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = address.ToString(),
                CertificateChainPolicy = new() { DisableCertificateDownloads = true, RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck }
            }, ct).ConfigureAwait(false);
            var channel = new CastChannel(tls);
            try
            {
                await channel.JoinAsync(Platform, ct).ConfigureAwait(false);
                return channel;
            }
            catch
            {
                await channel.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public Task JoinAsync(string destination, CancellationToken ct) =>
        SendAsync(destination, ConnectionNs, new { type = "CONNECT", origin = new { } }, ct);

    public async Task<JsonElement> RequestAsync(string to, string ns, Func<int, object> message, CancellationToken ct)
    {
        // A single outstanding command preserves ordering when a timer polls
        // status during a seek. The reader also handles unsolicited broadcasts.
        await _request.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var response = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            int id = ++_nextId;
            _pending = new Pending(id, to, ns, response);
            if (_failure is not null)
                throw new IOException("The Google Cast connection closed.", _failure);
            await SendAsync(to, ns, message(id), ct).ConfigureAwait(false);
            var result = await response.Task.WaitAsync(ct).ConfigureAwait(false);
            var type = result.GetProperty("type").GetString();
            if (type is not ("RECEIVER_STATUS" or "MEDIA_STATUS"))
            {
                throw new IOException(type switch
                {
                    "LAUNCH_ERROR" => "Google Cast could not start the media receiver. Check the TV’s internet connection.",
                    "LOAD_FAILED" or "LOAD_CANCELLED" => "Google Cast could not play this video. Check the format and the PC’s firewall.",
                    _ => $"Google Cast rejected the request ({type})."
                });
            }
            return result;
        }
        finally
        {
            _pending = null;
            _request.Release();
        }
    }

    private async Task SendAsync(string destination, string ns, object body, CancellationToken ct)
    {
        var bytes = CastFrame.Encode(_sender, destination, ns, body);
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try { await _stream.WriteAsync(bytes, ct).ConfigureAwait(false); }
        finally { _send.Release(); }
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        try { await work(_lifetime.Token).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _failure ??= ex;
            _pending?.Response.TrySetException(new IOException("The Google Cast connection closed.", _failure));
            _lifetime.Cancel();
        }
    }

    private async Task HeartbeatAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            await SendAsync(Platform, HeartbeatNs, new { type = "PING" }, ct).ConfigureAwait(false);
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            var frame = await CastFrame.ReadAsync(_stream, ct).ConfigureAwait(false);
            var body = frame.Body;
            if ((frame.Destination != _sender && frame.Destination != "*") ||
                body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("type", out var type))
                continue;
            switch (frame.Namespace, type.GetString())
            {
                case (HeartbeatNs, "PING"):
                    await SendAsync(frame.Source, HeartbeatNs, new { type = "PONG" }, ct).ConfigureAwait(false);
                    continue;
                case (ConnectionNs, "CLOSE"):
                    throw new IOException("The TV closed the Google Cast session.");
                case (MediaNs, "MEDIA_STATUS"):
                    MediaStatus?.Invoke(frame.Source, body);
                    break;
            }

            if (_pending is { } p && frame.Namespace == p.Namespace && frame.Source == p.Peer &&
                body.TryGetProperty("requestId", out var id) && id.ValueKind == JsonValueKind.Number &&
                id.TryGetInt32(out int requestId) && p.Id == requestId)
                p.Response.TrySetResult(body);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        _stream.Dispose();
        await _tasks.ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
