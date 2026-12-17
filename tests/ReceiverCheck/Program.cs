using System.Diagnostics;
using Vesper.Cast;
using Vesper.Core;
using Vesper.Dlna;
using Vesper.Player;

bool adaptive = args is ["dlna", _, _, "--adaptive"];
bool audio = args is ["dlna", _, "--audio"];
bool monitor = adaptive || args is ["dlna", _, _, "--direct"];
if (!monitor && args is not [("dlna" or "cast")] and not [("dlna" or "cast"), _, _])
{
    Console.WriteLine("ReceiverCheck dlna|cast [local-receiver-IP test-video-path [--adaptive|--direct]]");
    Console.WriteLine("ReceiverCheck dlna local-receiver-IP --audio  (read only)");
    return 2;
}

IReceiverProvider provider = args[0] == "dlna" ? new DlnaProvider() : new CastProvider();
var testLength = TimeSpan.FromSeconds(monitor ? 180 : 60);
using var timeout = new CancellationTokenSource(testLength + TimeSpan.FromMinutes(1));
var ct = timeout.Token;
Console.CancelKeyPress += (_, e) => { e.Cancel = true; timeout.Cancel(); };
if (args.Length == 1)
{
    int found = 0;
    await provider.DiscoverAsync(receiver =>
    {
        Interlocked.Increment(ref found);
        Console.WriteLine($"{receiver.Kind}   {receiver.Address}   {receiver.Name}   {receiver.ServiceType}");
    }, ct);
    Console.WriteLine($"{found} receivers");
    return 0;
}
if (!Network.TryParseLocal(args[1], out var ip)) return 2;
var tv = await provider.FindAsync(ip, ct);
if (tv == null) { Console.WriteLine("Selected receiver not found."); return 1; }

if (audio)
{
    if (!TvAudio.IsSupported(tv)) { Console.WriteLine("No native TV sound controls advertised."); return 1; }
    // Keep this path separate from playback. It is safe during an existing session.
    async Task<bool> ReadSettingAsync<T>(string name, Func<Receiver, CancellationToken, Task<T>> read)
    {
        try { Console.WriteLine($"{name} = {await read(tv, ct)}"); return true; }
        catch (Exception ex) { Console.WriteLine($"{name} unavailable. {ex.Message}"); return false; }
    }
    var results = await Task.WhenAll(ReadSettingAsync("Volume", TvAudio.GetVolumeAsync),
        ReadSettingAsync("Muted", TvAudio.GetMuteAsync));
    return results.All(ok => ok) ? 0 : 1;
}

var video = Video.Open(args[2]);
var info = await MediaTools.ProbeAsync(video.FilePath!, ct);
Console.WriteLine($"Test clip, {info?.Duration} / {info?.Height}p / {info?.Codec} / {video.Size} bytes");
var clock = Stopwatch.StartNew();
Vesper.Server.MediaServer? server = null;
await using var playback = await Playback.StartAsync(provider, tv, video,
    adaptive ? PlaybackMode.Adaptive4K : PlaybackMode.Direct, new Progress<string>(Console.WriteLine), ct,
    info?.Duration, serverStarted: (value, _) => server = value);
Console.WriteLine($"Play acknowledged at {clock.Elapsed.TotalMilliseconds:F0} ms, server {playback.Source.Url.Authority}");
bool started = false, progressed = false, ended = false;
int terminalReports = 0;
var movement = new PlaybackClock();
TimeSpan? startedAt = null, firstPosition = null, observedAt = null, lastPosition = null;
int stalls = 0;
bool stalled = false;
using var sampling = new CancellationTokenSource();
var sampleTask = SampleAsync(sampling.Token);
async Task SampleAsync(CancellationToken token)
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
    try
    {
        while (await timer.WaitForNextTickAsync(token))
        {
            if (server?.InspectTransfer() is { Socket: { } sample } transfer)
                Console.WriteLine($"{clock.Elapsed.TotalSeconds:F2}s  TCP {sample.BytesOut} sent, {sample.Retransmitted} retransmitted, " +
                    $"RTT {sample.RoundTripUs / 1000d:F1} ms, window {sample.ReceiveWindow}, {sample.Timeouts} timeouts, " +
                    $"GET {transfer.Id}, QoS {transfer.VideoQosResult}, video {server.VideoKbps} kbps");
        }
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
}
try
{
    while (clock.Elapsed < testLength && !ct.IsCancellationRequested)
    {
        await Task.Delay(750, ct);
        PlaybackStatus status;
        try { status = await playback.Session.GetStatusAsync(ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Console.WriteLine($"Status unavailable. {playback.BytesSent} bytes. {ex.Message}");
            continue;
        }
        Console.WriteLine($"{clock.Elapsed.TotalSeconds:F2}s  {status.State}  {status.Position} / {status.Duration}  " +
            $"requested={!playback.WaitingForRequest}, {playback.BytesSent} bytes. {status.Message}");
        var update = new PlayerUpdate(status, playback.BytesSent, playback.WaitingForRequest);
        started |= status.State == PlaybackState.Playing && !update.IsStarting;
        progressed |= started && status.Position?.TotalSeconds > 1;
        if (status.State == PlaybackState.Playing && status.Position > TimeSpan.Zero)
        {
            startedAt ??= clock.Elapsed;
            observedAt = clock.Elapsed;
            firstPosition ??= status.Position;
            lastPosition = status.Position;
        }
        bool frozen = movement.Observe(status, clock.Elapsed);
        if (frozen && !stalled) stalls++;
        stalled = frozen;
        if (status.State == PlaybackState.Error) break;
        terminalReports = status.State is PlaybackState.Stopped or PlaybackState.Ended ? terminalReports + 1 : 0;
        if (terminalReports >= 2 && (progressed || clock.Elapsed.TotalSeconds > 30))
        {
            ended = true;
            break;
        }
    }
}
finally
{
    sampling.Cancel();
    await sampleTask;
    if (!ended)
    {
        using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await playback.Session.StopAsync(stopTimeout.Token);
    }
}
if (!started || !progressed || playback.BytesSent is not > 0) return 1;
if (!monitor) return ended ? 0 : 1;
if (startedAt == null || observedAt == null || firstPosition == null || lastPosition == null) return 1;
var elapsed = observedAt.Value - startedAt.Value;
var played = lastPosition.Value - firstPosition.Value;
Console.WriteLine($"Observed {elapsed.TotalSeconds:F2}s, advanced {played.TotalSeconds:F2}s, {stalls} stalls over 5s.");
// Do not give a passing result for a short prefix, missing reports or a stuck clock.
return elapsed >= testLength - TimeSpan.FromSeconds(20) && stalls == 0 &&
    (played - elapsed).Duration() <= TimeSpan.FromSeconds(2) &&
    clock.Elapsed - observedAt < TimeSpan.FromSeconds(8) ? 0 : 1;
