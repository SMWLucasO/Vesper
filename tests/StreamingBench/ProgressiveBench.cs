using System.Diagnostics;
using System.Globalization;
using System.Net;
using Vesper.Core;
using Vesper.Player;

internal sealed class ProgressiveBench(ReceiverKind kind) : IReceiverProvider, IPlaybackSession
{
    public ReceiverKind Kind => kind;
    private readonly Receiver device = new("Loopback", IPAddress.Loopback, kind, new Uri("http://127.0.0.1/"));

    public static async Task RunAsync(string path)
    {
        var video = Video.Open(path);
        var info = await MediaTools.ProbeAsync(video.FilePath!, default);
        if (info?.Duration is not { TotalMinutes: >= 2 } duration)
            throw new ArgumentException("Use a synthetic clip of at least two minutes.");
        foreach (var target in new[] { ReceiverKind.Dlna, ReceiverKind.Cast })
        {
            var receiver = new ProgressiveBench(target);
            await receiver.CheckAsync(video, duration);
        }
    }

    public static async Task CheckDirectAsync(string path)
    {
        var video = Video.Open(path);
        var info = await MediaTools.ProbeAsync(video.FilePath!, default);
        if (info?.Duration is not { TotalSeconds: >= 5 } duration)
            throw new ArgumentException("Expected a video with a known duration of at least five seconds.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        var ct = limit.Token;
        var receiver = new ProgressiveBench(ReceiverKind.Dlna);
        await using var player = await Playback.StartAsync(receiver, receiver.device, video, PlaybackMode.Direct,
            new Progress<string>(), ct, duration);
        string url = player.Source.Url.AbsoluteUri;
        await CheckSeeksAsync(video.FilePath!, url, [1, (int)duration.TotalSeconds / 2, (int)duration.TotalSeconds - 3], ct);

        // Compare encoded packets instead of container bytes. Fast-start MP4 is
        // allowed to relocate the movie index without changing either track.
        string[] output = ["-map", "0:V:0", "-map", "0:a:0?", "-c", "copy", "-f", "streamhash", "-hash", "sha256", "-"];
        var expected = await DecodeAsync(["-protocol_whitelist", "file", "-i", video.FilePath!, .. output], ct);
        var watch = Stopwatch.StartNew();
        var streamed = await DecodeAsync(["-protocol_whitelist", "http,tcp", "-i", url, .. output], ct);
        watch.Stop();
        // Both FFmpeg streamhash v1 and v2 prefix the video result with its stream index.
        if (!expected.Split('\n').Any(line => line.StartsWith("0,", StringComparison.Ordinal)) || streamed != expected)
            throw new InvalidDataException("Stream hashes changed during direct play.");
        Console.WriteLine($"Matched {info.Height}p {info.Codec} and any accompanying audio in {watch.Elapsed.TotalSeconds:F2}s " +
            $"({duration.TotalSeconds / watch.Elapsed.TotalSeconds:F1}x real time on loopback).");
    }

    private static async Task CheckSeeksAsync(string path, string url, int[] positions, CancellationToken ct)
    {
        foreach (var seconds in positions)
        {
            string[] before = ["-ss", seconds.ToString(CultureInfo.InvariantCulture), "-i"];
            string[] after = ["-map", "0:v:0", "-frames:v", "1", "-f", "hash", "-hash", "sha256", "-"];
            var local = await DecodeAsync(["-protocol_whitelist", "file", .. before, path, .. after], ct);
            var remote = await DecodeAsync(["-protocol_whitelist", "http,tcp", .. before, url, .. after], ct);
            if (!local.StartsWith("SHA256=") || local != remote)
                throw new InvalidDataException($"Frame hash mismatch after seeking to {seconds}s.");
            Console.WriteLine($"Frame matched at {TimeSpan.FromSeconds(seconds)}.");
        }
    }

    public static async Task CheckMovieAsync(string path)
    {
        var video = Video.Open(path);
        var info = await MediaTools.ProbeAsync(video.FilePath!, default);
        if (info?.Duration is not { TotalHours: >= 1 } duration)
            throw new ArgumentException("Expected a feature film of at least an hour.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        var ct = limit.Token;
        var receiver = new ProgressiveBench(ReceiverKind.Dlna);
        await using (var player = await Playback.StartAsync(receiver, receiver.device, video, PlaybackMode.Direct,
            new Progress<string>(), ct, duration))
        {
            var url = player.Source.Url.AbsoluteUri;
            Console.WriteLine($"Testing {video.Title}, {duration}, {video.Size:N0} bytes.");
            await CheckSeeksAsync(video.FilePath!, url,
                [1, (int)duration.TotalSeconds / 2, 3599, (int)duration.TotalSeconds - 3], ct);
            var watch = Stopwatch.StartNew();
            var report = await DecodeAsync(["-progress", "pipe:1", "-protocol_whitelist", "http,tcp",
                "-i", url, "-map", "0:v:0", "-map", "0:a:0?", "-f", "null", "-"], ct);
            var lines = report.Split('\n', StringSplitOptions.TrimEntries);
            var us = long.Parse(lines.Last(line => line.StartsWith("out_time_us=")).Split('=')[1], CultureInfo.InvariantCulture);
            var time = TimeSpan.FromMicroseconds(us);
            if (!lines.Contains("progress=end") || (time - duration).Duration() > TimeSpan.FromSeconds(1))
                throw new InvalidDataException($"Expected {duration} but decoder ended at {time}.");
            Console.WriteLine($"Decoded {time} of audio/video through loopback in {watch.Elapsed.TotalSeconds:F2}s. " +
                $"Final {lines.Last(line => line.StartsWith("frame="))}.");
        }

        var offset = TimeSpan.FromSeconds(Math.Min(3660, duration.TotalSeconds - 30));
        await receiver.CheckAsync(video, duration, offset);
        // Go beyond each encoder's initial burst. Both renderers must
        // wait for new parts, cross segment boundaries, then see a natural EOF.
        await Task.WhenAll(receiver.CheckTailAsync(video, duration, ct),
            new ProgressiveBench(ReceiverKind.Cast).CheckTailAsync(video, duration, ct));
        await RecoveryBench.CheckAsync(video, duration, ct);
    }

    private async Task CheckTailAsync(Video video, TimeSpan duration, CancellationToken ct)
    {
        var tail = TimeSpan.FromSeconds(kind == ReceiverKind.Dlna ? 405 : 135);
        var start = duration - tail;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var clock = Stopwatch.StartNew();
        await using var player = await Playback.StartAsync(this, device, video, PlaybackMode.LowBandwidth,
            new Progress<string>(), timeout.Token, duration, start);
        string[] liveOptions = kind == ReceiverKind.Cast ? ["-live_start_index", "0"] : [];
        var report = await DecodeAsync(["-progress", "pipe:1", "-protocol_whitelist", "http,tcp", .. liveOptions,
            "-i", player.Source.Url.AbsoluteUri, "-map", "0:v:0", "-map", "0:a:0?", "-f", "null", "-"], timeout.Token);
        var lines = report.Split('\n', StringSplitOptions.TrimEntries);
        var us = long.Parse(lines.Last(line => line.StartsWith("out_time_us=")).Split('=')[1], CultureInfo.InvariantCulture);
        var time = TimeSpan.FromMicroseconds(us);
        if (!lines.Contains("progress=end") || (time - tail).Duration() > TimeSpan.FromSeconds(1))
            throw new InvalidDataException($"{kind} tail ended early at {time}.");
        if (clock.Elapsed < TimeSpan.FromSeconds(35))
            throw new InvalidDataException($"{kind} failed to pace the final 45s after building its lead.");
        Console.WriteLine($"{kind} decoded {time} from {start} through EOF in {clock.Elapsed.TotalSeconds:F2}s, " +
            $"{player.BytesSent * 8 / time.TotalSeconds / 1000:F0} kbps of video plus transport data.");
    }

    private async Task CheckAsync(Video video, TimeSpan duration, TimeSpan? offset = null)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        var clock = Stopwatch.StartNew();
        var player = await Playback.StartAsync(this, device, video, PlaybackMode.LowBandwidth,
            new Progress<string>(), ct, duration, offset);
        await using (player)
        {
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            var url = player.Source.Url;
            if (player.Source.Duration != duration - offset.GetValueOrDefault() ||
                player.PreparedThrough < offset.GetValueOrDefault())
                throw new InvalidDataException("Stream timestamps are inconsistent with the bookmark.");
            if (kind == ReceiverKind.Cast)
            {
                var manifest = await client.GetStringAsync(url, ct);
                if (manifest.Contains("#EXT-X-ENDLIST")) throw new InvalidDataException("Waited for the whole file");
                var parts = manifest.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.EndsWith(".ts")).ToArray();
                if (parts.Length < 4) throw new InvalidDataException("Not enough initial segments");
                url = new(url, parts[0]);
            }

            // Act like a receiver probing the first packet, then reopening for playback.
            await using (var probe = await client.GetStreamAsync(url, ct))
            {
                var packet = new byte[188];
                await probe.ReadExactlyAsync(packet, ct);
                if (packet[0] != 0x47 || player.PreparedThrough >= duration)
                    throw new InvalidDataException("Invalid first packet or conversion finished before streaming");
                Console.WriteLine($"{kind} first video packet in {clock.Elapsed.TotalMilliseconds:F0} ms " +
                    $"for {duration.TotalSeconds:F0}s input.");
            }

            string[] options = kind == ReceiverKind.Cast ? ["-live_start_index", "0"] : [];
            await DecodeAsync(["-protocol_whitelist", "http,tcp",
                .. options, "-i", player.Source.Url.AbsoluteUri, "-t", "24", "-map", "0:v:0", "-map", "0:a:0?",
                "-f", "null", "-"], ct);
            if (duration - offset.GetValueOrDefault() > TimeSpan.FromSeconds(100) && player.PreparedThrough >= duration)
                throw new InvalidDataException("The whole input was prepared");
            Console.WriteLine($"Decoded 24s from {offset.GetValueOrDefault()} in {clock.Elapsed.TotalSeconds:F2}s from startup. " +
                $"Encoder at {player.PreparedThrough?.TotalSeconds:F1}s.");
            clock.Restart();
        }
        Console.WriteLine($"Stopped early in {clock.Elapsed.TotalMilliseconds:F0} ms.");
    }

    private static async Task<string> DecodeAsync(string[] args, CancellationToken ct)
    {
        var decoder = new ProcessStartInfo
        {
            FileName = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(entry => entry.Trim('"')).Where(Path.IsPathFullyQualified)
                .Select(entry => Path.Combine(entry, "ffmpeg.exe")).First(File.Exists),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (string arg in new[] { "-nostdin", "-v", "error", "-xerror" }.Concat(args))
            decoder.ArgumentList.Add(arg);
        using var child = Process.Start(decoder)!;
        try
        {
            var errors = child.StandardError.ReadToEndAsync(ct);
            var output = child.StandardOutput.ReadToEndAsync(ct);
            await child.WaitForExitAsync(ct);
            var error = await errors;
            if (child.ExitCode != 0 || !string.IsNullOrWhiteSpace(error)) throw new IOException(error);
            return await output;
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    public Task<IPlaybackSession> PlayAsync(Receiver receiver, MediaSource source, CancellationToken ct) =>
        Task.FromResult<IPlaybackSession>(this);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public Task DiscoverAsync(Action<Receiver> found, CancellationToken ct) => throw new NotSupportedException();
    public Task<Receiver?> FindAsync(IPAddress address, CancellationToken ct) => throw new NotSupportedException();
    public Task PauseAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task ResumeAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => throw new NotSupportedException();
    public Task StopAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<PlaybackStatus> GetStatusAsync(CancellationToken ct) => throw new NotSupportedException();
}
