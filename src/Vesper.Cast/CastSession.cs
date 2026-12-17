using System.Text.Json;
using Vesper.Core;

namespace Vesper.Cast;

internal sealed class CastSession : IPlaybackSession
{
    private const string DefaultReceiver = "CC1AD845";
    private readonly CastChannel _channel;
    private sealed record App(string TransportId, string SessionId);
    private readonly App _app;
    private readonly MediaSource _source;
    private readonly long _loadStarted = Environment.TickCount64;
    private volatile int _loadRequest;
    private long _id = -1;
    private volatile PlaybackStatus _status;
    private int _disposed;

    private CastSession(CastChannel channel, App app, MediaSource source)
    {
        _channel = channel;
        _app = app;
        _source = source;
        _status = new PlaybackStatus(PlaybackState.Buffering, Duration: source.Duration);
        _channel.MediaStatus += OnStatus;
    }

    public static Task<JsonElement> GetReceiverStatusAsync(CastChannel channel, CancellationToken ct) =>
        channel.RequestAsync(CastChannel.Platform, CastChannel.ReceiverNs,
            requestId => new { type = "GET_STATUS", requestId }, ct);

    private static App? RunningReceiver(JsonElement response)
    {
        if (response.GetProperty("status").TryGetProperty("applications", out var apps) &&
            apps.ValueKind == JsonValueKind.Array)
        {
            foreach (var app in apps.EnumerateArray())
                if (app.TryGetProperty("appId", out var appId) && appId.GetString() == DefaultReceiver &&
                    app.TryGetProperty("transportId", out var transport) && transport.GetString() is { Length: > 0 } peer &&
                    app.TryGetProperty("sessionId", out var session) && session.GetString() is { Length: > 0 } id)
                    return new App(peer, id);
        }
        return null;
    }

    public static async Task<CastSession> StartAsync(CastChannel channel, MediaSource source, CancellationToken ct)
    {
        var receiver = await GetReceiverStatusAsync(channel, ct).ConfigureAwait(false);
        var app = RunningReceiver(receiver);
        if (app is null)
        {
            var launched = await channel.RequestAsync(CastChannel.Platform, CastChannel.ReceiverNs,
                requestId => new { type = "LAUNCH", appId = DefaultReceiver, requestId }, ct).ConfigureAwait(false);
            app = RunningReceiver(launched);
            while (app is null)
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
                app = RunningReceiver(await GetReceiverStatusAsync(channel, ct).ConfigureAwait(false));
            }
        }
        await channel.JoinAsync(app.TransportId, ct).ConfigureAwait(false);
        var media = new Dictionary<string, object>
        {
            ["contentId"] = source.Url.AbsoluteUri,
            ["streamType"] = source.IsProgressive ? "LIVE" : "BUFFERED",
            ["contentType"] = source.ContentType,
            ["metadata"] = new { metadataType = 1, title = source.Title }
        };
        if (source.IsProgressive)
        {
            // MPEG-TS audio/video in a growing HLS EVENT playlist. Cast detects
            // the end from EXT-X-ENDLIST. The full file length stays local.
            media["hlsSegmentFormat"] = "ts";
            media["hlsVideoSegmentFormat"] = "mpeg2_ts";
        }
        else if (source.Duration is { } duration && duration > TimeSpan.Zero)
            media["duration"] = duration.TotalSeconds;
        // Subscribe before LOAD. A fast receiver can send the first progress
        // or error broadcast directly after the correlated response.
        var session = new CastSession(channel, app, source);
        try
        {
            await channel.RequestAsync(app.TransportId, CastChannel.MediaNs, requestId =>
            {
                session._loadRequest = requestId;
                // Omit currentTime for a sliding playlist so Cast joins the live
                // edge. A growing movie playlist still starts at the beginning.
                return source.IsProgressive && !source.IsLive
                    ? new { type = "LOAD", requestId, sessionId = app.SessionId, autoplay = true, media, currentTime = 0 }
                    : new { type = "LOAD", requestId, sessionId = app.SessionId, autoplay = true, media };
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (session._id >= 0)
        {
            // Cancellation can race with the LOAD acknowledgement. Never stop
            // the entire receiver or an unconfirmed media session.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await session.StopAsync(timeout.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException) { }
            throw;
        }
        if (session._id < 0)
            throw new IOException("Google Cast did not open the video.");
        if (session._status.State == PlaybackState.Error)
            throw new IOException(session._status.Message);
        return session;
    }

    public Task PauseAsync(CancellationToken ct) => CommandAsync("PAUSE", null, ct);
    public Task ResumeAsync(CancellationToken ct) => CommandAsync("PLAY", null, ct);
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => CommandAsync("SEEK", position, ct);

    public async Task StopAsync(CancellationToken ct)
    {
        if (IsIdle) return;
        await CommandAsync("STOP", null, ct).ConfigureAwait(false);
        _status = _status with { State = PlaybackState.Stopped };
    }

    private bool IsIdle => _status.State is PlaybackState.Ended or PlaybackState.Error or PlaybackState.Stopped;

    public async Task<PlaybackStatus> GetStatusAsync(CancellationToken ct)
    {
        try { await CommandAsync("GET_STATUS", null, ct).ConfigureAwait(false); }
        catch (IOException) when (!ct.IsCancellationRequested && _channel.IsClosed)
        {
            // A closed Cast socket cannot recover by polling. Let the host
            // release the local stream and any ongoing encoder promptly.
            if (!IsIdle)
                _status = _status with { State = PlaybackState.Error, Message = "The Google Cast connection closed." };
        }
        return _status;
    }

    private async Task CommandAsync(string type, TimeSpan? position, CancellationToken ct)
    {
        if (IsIdle) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var sessionId = _app.SessionId;
            await _channel.RequestAsync(_app.TransportId, CastChannel.MediaNs,
                requestId => position is null
                    ? new { type, requestId, sessionId, mediaSessionId = _id }
                    : new { type, requestId, sessionId, mediaSessionId = _id, currentTime = Math.Max(0, position.Value.TotalSeconds) },
                timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The TV did not respond to Google Cast.");
        }
    }

    private static TimeSpan? Seconds(JsonElement value, string name)
    {
        if (value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number &&
            property.TryGetDouble(out var seconds) && seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
            return TimeSpan.FromSeconds(seconds);
        return null;
    }

    private static string? ContentId(JsonElement status)
    {
        if (!status.TryGetProperty("media", out var media) || media.ValueKind != JsonValueKind.Object)
            return null;
        if (media.TryGetProperty("contentId", out var id) && id.ValueKind == JsonValueKind.String)
            return id.GetString();
        return media.TryGetProperty("contentUrl", out var url) && url.ValueKind == JsonValueKind.String
            ? url.GetString() : null;
    }

    private void OnStatus(string transport, JsonElement message)
    {
        if (IsIdle || transport != _app.TransportId || !message.TryGetProperty("status", out var statuses))
            return;
        bool loading = _id < 0;
        int request = message.TryGetProperty("requestId", out var requestId) &&
            requestId.ValueKind == JsonValueKind.Number && requestId.TryGetInt32(out int value) ? value : 0;
        if (loading && (request == 0 || request != _loadRequest)) return;
        foreach (var status in statuses.EnumerateArray())
        {
            if (!status.TryGetProperty("mediaSessionId", out var id)) continue;
            if (!loading && id.GetInt64() != _id) continue;
            // Media details are optional on incremental reports. A different
            // URL, even under a reused ID, is another sender's playback.
            string? content = ContentId(status);
            if (content is not null && content != _source.Url.AbsoluteUri) continue;
            if (loading && content is null && statuses.GetArrayLength() != 1) continue;
            if (loading) _id = id.GetInt64();
            var state = status.GetProperty("playerState").GetString() switch
            {
                "PLAYING" => PlaybackState.Playing,
                "PAUSED" => PlaybackState.Paused,
                "BUFFERING" or "LOADING" => PlaybackState.Buffering,
                "IDLE" when status.TryGetProperty("idleReason", out var reason) => reason.GetString() switch
                {
                    "FINISHED" => PlaybackState.Ended,
                    "ERROR" => PlaybackState.Error,
                    _ => PlaybackState.Stopped
                },
                // A receiver may be idle without an idleReason while it opens
                // the playlist. Keep polling briefly for the first segment.
                "IDLE" when _status.State == PlaybackState.Buffering &&
                    Environment.TickCount64 - _loadStarted < 10_000 => PlaybackState.Buffering,
                "IDLE" => PlaybackState.Stopped,
                _ => PlaybackState.Unknown
            };
            var duration = status.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Object
                ? Seconds(media, "duration") : null;
            // While encoding, the receiver may report only the few seconds
            // announced in the current playlist, not the length of the movie.
            if (_source.IsProgressive)
                duration = _source.Duration;
            _status = new(state, Seconds(status, "currentTime") ?? _status.Position, duration ?? _status.Duration,
                state == PlaybackState.Error ? "Google Cast could not play this video. Check the format and the PC’s firewall." : null);
            return;
        }
        // A final notification for the previous video can arrive after our
        // LOAD response. Its idle state says nothing about our stream.
        if (request == 0 && statuses.GetArrayLength() > 0 &&
            statuses.EnumerateArray().All(item => item.GetProperty("playerState").GetString() == "IDLE")) return;
        _status = _status with { State = PlaybackState.Stopped };
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return default;
        _channel.MediaStatus -= OnStatus;
        return _channel.DisposeAsync();
    }
}
