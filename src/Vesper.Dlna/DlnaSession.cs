using System.Globalization;
using System.Net;
using System.Xml;
using System.Xml.Linq;
using Vesper.Core;

namespace Vesper.Dlna;

internal sealed class DlnaSession(Receiver receiver, MediaSource source) : IPlaybackSession, IPlaybackRecovery
{
    private const string ReplacedMessage = "The TV is playing a different video.";
    private static readonly PlaybackStatus Replaced = new(PlaybackState.Ended, Message: ReplacedMessage);
    private readonly string _service = receiver.ServiceType ?? Upnp.Transport + "1";
    private bool _canReadPosition = true;
    private bool _useMediaUri;
    private bool _trackChecked;
    private bool _trackConfirmed;
    private string? _pendingReplacement;
    private bool _replaced;
    private bool _disposed;

    internal async Task StartAsync(CancellationToken ct)
    {
        var uri = source.Url.AbsoluteUri;
        var metadata = Metadata(source);
        while (true)
        {
            try
            {
                await InvokeAsync("SetAVTransportURI", ct, new XElement("CurrentURI", uri),
                    new XElement("CurrentURIMetaData", metadata)).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (ex is Fault { Code: 701 } || LostReply(ex, ct))
            {
                // A failed HTTP exchange doesn't tell us whether the TV accepted
                // the URI. Never issue a blind Stop or replay the assignment.
                var state = await ConfirmAsync("SetAVTransportURI", ct).ConfigureAwait(false);
                if (state is PlaybackState.Playing or PlaybackState.Buffering) return;
                if (state != PlaybackState.Stopped) throw;
                break;
            }
            catch (Exception ex) when (metadata.Length != 0 && ex is
                Fault { Code: 402 or 501 or 600 or 714 or 716 } or
                HttpRequestException { StatusCode: HttpStatusCode.BadRequest })
            {
                // Older DMRs can reject DIDL-Lite but accept the URL alone.
                metadata = "";
            }
        }

        await PlayAsync(ct).ConfigureAwait(false);
    }

    private async Task PlayAsync(CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await InvokeAsync("Play", ct, new XElement("Speed", 1)).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is Fault { Code: 701 } || LostReply(ex, ct))
            {
                var state = await ConfirmAsync("Play", ct).ConfigureAwait(false);
                if (state is PlaybackState.Playing or PlaybackState.Buffering) return;
                // 701 explicitly rejects a transition. A dropped response doesn't.
                // Retry a rejected Play once, only with this exact URI still stopped.
                if (attempt != 0 || ex is not Fault { Code: 701 } || state != PlaybackState.Stopped) throw;
            }
        }
    }

    private static bool LostReply(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is OperationCanceledException or TimeoutException or IOException or XmlException
            or HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout };

    // On lossy links either the command or its reply can be lost. Reconcile
    // with read-only requests, using a stricter comparison than normal polling.
    // The full URI, including a signed query string, must still belong to us.
    private async Task<PlaybackState> ConfirmAsync(string action, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(9));
        for (int check = 0; check < 2; check++)
        {
            try
            {
                if (check != 0) await Task.Delay(Random.Shared.Next(250, 450), limit.Token).ConfigureAwait(false);
                var status = await TransportAsync(limit.Token).ConfigureAwait(false);
                var position = await PositionAsync(limit.Token, checkTrack: false).ConfigureAwait(false);
                var uri = position?.Field("TrackURI");
                if (uri is null or "" or "NOT_IMPLEMENTED")
                {
                    uri = await CurrentUriAsync(limit.Token).ConfigureAwait(false);
                    if (uri == source.Url.AbsoluteUri) _useMediaUri = true;
                }
                if (uri != source.Url.AbsoluteUri)
                {
                    ObserveTrack(uri);
                    return PlaybackState.Unknown;
                }
                ObserveTrack(uri);
                if (_replaced) return PlaybackState.Unknown;
                if (check == 0 && (status.State == PlaybackState.Buffering ||
                    (action == "Play" && status.State == PlaybackState.Stopped))) continue;
                return status.State;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && (ex is Fault || LostReply(ex, ct)))
            {
                if (ex is Fault || limit.IsCancellationRequested) break;
            }
        }
        ct.ThrowIfCancellationRequested();
        return PlaybackState.Unknown;
    }

    public Task PauseAsync(CancellationToken ct) => ControlAsync("Pause", ct);

    public Task ResumeAsync(CancellationToken ct) => ControlAsync("Play", ct);

    public Task StopAsync(CancellationToken ct) => ControlAsync("Stop", ct);

    private async Task ControlAsync(string action, CancellationToken ct, params XElement[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // InstanceID 0 is shared with every other controller. Check even before
        // the first poll, but skip redundant requests on TVs that omit TrackURI.
        if (!_replaced && (!_trackChecked || _trackConfirmed || _pendingReplacement != null))
            await PositionAsync(ct).ConfigureAwait(false);
        if (_replaced || _pendingReplacement != null)
        {
            if (action == "Stop") return;
            throw new InvalidOperationException(ReplacedMessage);
        }
        if (action == "Play") await PlayAsync(ct).ConfigureAwait(false);
        else await InvokeAsync(action, ct, args).ConfigureAwait(false);
    }

    public async Task SeekAsync(TimeSpan position, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
        if (source.IsProgressive)
            throw new NotSupportedException("Seeking isn’t available while converting the video for streaming.");
        Task Seek(string mode) => ControlAsync("Seek", ct, new XElement("Unit", mode),
            new XElement("Target", Clock(position)));
        try
        {
            await Seek("REL_TIME").ConfigureAwait(false);
        }
        catch (Fault ex) when (ex.Code == 710)
        {
            await Seek("ABS_TIME").ConfigureAwait(false);
        }
    }

    public async Task<bool> IsStillPlayingAsync(TimeSpan stalledPosition, CancellationToken ct)
    {
        // Never skip over missing material, resume a paused player, or act on a
        // stale status from before a user switched inputs or moved the playhead.
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if ((!source.IsProgressive && !source.Length.HasValue) || _replaced || _pendingReplacement != null ||
            stalledPosition <= TimeSpan.Zero)
            return false;
        if ((await TransportAsync(ct).ConfigureAwait(false)).State != PlaybackState.Playing)
            return false;
        var current = await PositionAsync(ct).ConfigureAwait(false);
        return !_replaced && _pendingReplacement == null && current?.Field("TrackURI") == source.Url.AbsoluteUri &&
            ParseClock(current.Field("RelTime")) == stalledPosition;
    }

    public async Task<bool> TryStopStreamAsync(TimeSpan stalledPosition, Func<bool> stillInterrupted, CancellationToken ct)
    {
        if (!source.IsProgressive || !await IsStillPlayingAsync(stalledPosition, ct).ConfigureAwait(false) ||
            !stillInterrupted()) return false;
        // A missing or ambiguous Stop reply must never trigger automatic playback.
        await InvokeAsync("Stop", ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> TryRefreshAsync(TimeSpan stalledPosition, CancellationToken ct)
    {
        if (source.IsProgressive || !source.Length.HasValue ||
            !await IsStillPlayingAsync(stalledPosition, ct).ConfigureAwait(false))
            return false;
        await InvokeAsync("Seek", ct, new XElement("Unit", "REL_TIME"),
            new XElement("Target", Clock(stalledPosition))).ConfigureAwait(false);
        return true;
    }

    public async Task<PlaybackStatus> GetStatusAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_replaced) return Replaced;
        var status = await TransportAsync(ct).ConfigureAwait(false);
        if (status.State is PlaybackState.Error or PlaybackState.Stopped or PlaybackState.Ended)
            return status;

        var info = await PositionAsync(ct, status.State is PlaybackState.Playing or PlaybackState.Paused)
            .ConfigureAwait(false);
        if (_replaced) return Replaced;
        if (_pendingReplacement != null) return new(PlaybackState.Buffering);
        if (info == null) return status;
        var position = ParseClock(info.Field("RelTime")) ?? ParseClock(info.Field("AbsTime"));
        var duration = ParseClock(info.Field("TrackDuration"));
        return status with { Position = position, Duration = duration > TimeSpan.Zero ? duration : null };
    }

    private async Task<XElement?> PositionAsync(CancellationToken ct, bool checkTrack = true)
    {
        XElement? info = null;
        if (_canReadPosition)
        {
            try
            {
                info = await InvokeAsync("GetPositionInfo", ct).ConfigureAwait(false);
            }
            catch (Fault ex)
            {
                if (ex.Code is 401 or 602) _canReadPosition = false;
            }
        }
        if (checkTrack)
        {
            var uri = info?.Field("TrackURI");
            // Keep checking the same fallback that confirmed a lost response,
            // including on renderers with no GetPositionInfo implementation.
            if (_useMediaUri && uri is null or "" or "NOT_IMPLEMENTED")
                uri = await CurrentUriAsync(ct).ConfigureAwait(false);
            ObserveTrack(uri);
        }
        return info;
    }

    private async Task<string?> CurrentUriAsync(CancellationToken ct) =>
        (await InvokeAsync("GetMediaInfo", ct).ConfigureAwait(false)).Field("CurrentURI");

    private void ObserveTrack(string? value)
    {
        // Some TVs omit TrackURI or report placeholders, playlist segments or a
        // redirected URL. Query strings may be stripped. Never fetch the reported URI.
        _trackChecked = true;
        var previous = _pendingReplacement;
        _pendingReplacement = null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var track) || track.Scheme is not ("http" or "https")
            || track.AbsolutePath == "/" || source.Url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            return;

        var path = track.GetLeftPart(UriPartial.Path);
        if (path == source.Url.GetLeftPart(UriPartial.Path))
        {
            _trackConfirmed = true;
            return;
        }

        // A renderer can briefly report the old item on startup. A local server
        // never redirects, so two identical mismatches there also confirm a switch.
        if (_trackConfirmed || path == previous) _replaced = true;
        else if (source.IsProgressive || source.Length.HasValue) _pendingReplacement = path;
    }

    private async Task<PlaybackStatus> TransportAsync(CancellationToken ct)
    {
        var info = await InvokeAsync("GetTransportInfo", ct).ConfigureAwait(false);
        if (info.Field("CurrentTransportStatus") == "ERROR_OCCURRED")
            return new(PlaybackState.Error, Message: "The TV could not play this video. Check the file format and network.");
        return new(info.Field("CurrentTransportState") switch
        {
            "PLAYING" => PlaybackState.Playing,
            "PAUSED_PLAYBACK" or "PAUSED" => PlaybackState.Paused,
            "TRANSITIONING" or "BUFFERING" => PlaybackState.Buffering,
            "STOPPED" => PlaybackState.Stopped,
            "NO_MEDIA_PRESENT" => PlaybackState.Ended,
            _ => PlaybackState.Unknown
        });
    }

    private async Task<XElement> InvokeAsync(string action, CancellationToken ct, params XElement[] args)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var request = Upnp.SoapRequest(receiver.Endpoint, _service, action, [new XElement("InstanceID", 0), .. args]);
        using var response = await Upnp.Http.SendAsync(request, ct).ConfigureAwait(false);
        using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        XElement? result = null;
        if (body.Length > 0)
        {
            try
            {
                result = Upnp.ReadXml(body).Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Fault" || e.Name.LocalName == action + "Response");
            }
            catch (XmlException) when (!response.IsSuccessStatusCode) { }
        }
        if (result?.Name.LocalName == "Fault")
        {
            var detail = result.Descendants().FirstOrDefault(e => e.Name.LocalName == "UPnPError");
            int.TryParse(detail?.Field("errorCode"), out int code);
            throw new Fault(action, code, detail?.Field("errorDescription"));
        }
        response.EnsureSuccessStatusCode();
        if (result is null && (body.Length > 0 || action.StartsWith("Get", StringComparison.Ordinal)))
            throw new InvalidDataException($"The TV sent an unexpected reply to {action}.");
        return result ?? new XElement(action + "Response");
    }

    private static string Metadata(MediaSource source)
    {
        XNamespace didl = "urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/";
        const string fileFeatures = "DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";
        const string convertedFeatures = "DLNA.ORG_OP=00;DLNA.ORG_CI=1;DLNA.ORG_FLAGS=01700000000000000000000000000000";
        string features = source.IsProgressive ? convertedFeatures : source.Length.HasValue ? fileFeatures : "*";
        var res = new XElement(didl + "res",
            new XAttribute("protocolInfo", $"http-get:*:{source.ContentType}:{features}"), source.Url.AbsoluteUri);
        if (!source.IsProgressive && source.Length is long size) res.SetAttributeValue("size", size);
        if (source.Duration is TimeSpan duration) res.SetAttributeValue("duration", Clock(duration));
        var data = new XElement(didl + "DIDL-Lite",
            new XAttribute(XNamespace.Xmlns + "dc", dc), new XAttribute(XNamespace.Xmlns + "upnp", upnp),
            new XElement(didl + "item",
                new XAttribute("id", "1"), new XAttribute("parentID", "0"), new XAttribute("restricted", 1),
                new XElement(dc + "title", source.Title), new XElement(upnp + "class", "object.item.videoItem"), res));
        return data.ToString(SaveOptions.DisableFormatting);
    }

    private static string Clock(TimeSpan time) =>
        FormattableString.Invariant($"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");

    internal static TimeSpan? ParseClock(string? clock)
    {
        // UPnP uses unbounded hour fields rather than TimeSpan's day separator.
        if (clock?.Split(':') is not [var h, var m, var s]
            || !int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out int hours) || hours > 100_000
            || !int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) || minutes > 59
            || !double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds)
            || !(seconds >= 0 && seconds < 60))
            return null;
        return TimeSpan.FromSeconds(hours * 3600 + minutes * 60 + seconds);
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return ValueTask.CompletedTask;
    }

    private sealed class Fault(string action, int code, string? description)
        : InvalidOperationException($"The TV rejected {action} (DLNA {code}). {description}".Trim())
    {
        public int Code => code;
    }
}
