using System.Globalization;
using System.Text.Json;
using Vesper.Server;

namespace Vesper.Player;

public sealed record VideoInfo(TimeSpan? Duration, int Height, string Codec)
{
    public long? Size { get; init; }
}

public static partial class MediaTools
{
    public static async Task<byte[]?> PreviewAsync(string path, TimeSpan? duration, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        double seconds = Math.Min(45, duration?.TotalSeconds * 0.1 ?? 0);
        using var jpeg = new MemoryStream();
        try
        {
            // Seek to a nearby key frame. Keep the decode off the streaming path.
            await MediaProcess.RunAsync("ffmpeg", ["-v", "error", "-nostdin", "-protocol_whitelist", "file",
                "-ss", seconds.ToString("F3", CultureInfo.InvariantCulture), "-noaccurate_seek", "-threads", "2",
                "-i", path, "-map", "0:V:0", "-frames:v", "1",
                "-vf", "scale=960:540:force_original_aspect_ratio=decrease:force_divisible_by=2:reset_sar=1",
                "-c:v", "mjpeg", "-q:v", "3", "-f", "image2pipe", "pipe:1"],
                output => output.BaseStream.CopyToAsync(jpeg, timeout.Token), timeout.Token);
            return jpeg.Length == 0 ? null : jpeg.ToArray();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        { return null; }
    }

    public static async Task<VideoInfo?> ProbeAsync(string path, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var json = new System.Text.StringBuilder();
            await MediaProcess.RunLinesAsync("ffprobe", ["-v", "error", "-protocol_whitelist", "file", "-select_streams", "V:0",
                "-show_entries", "stream=codec_name,height:format=duration,size", "-of", "json", "-i", path], line => json.AppendLine(line), timeout.Token);
            using var doc = JsonDocument.Parse(json.ToString());
            var root = doc.RootElement;
            if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0) return null;
            var stream = streams[0];
            var height = stream.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
            var codec = stream.TryGetProperty("codec_name", out var c) ? c.GetString() ?? "" : "";
            TimeSpan? duration = null;
            long? size = null;
            if (root.TryGetProperty("format", out var format))
            {
                if (format.TryGetProperty("duration", out var d) &&
                    double.TryParse(d.GetString(), CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 31536000)
                    duration = TimeSpan.FromSeconds(seconds);
                if (format.TryGetProperty("size", out var s) &&
                    long.TryParse(s.GetString(), CultureInfo.InvariantCulture, out var bytes) && bytes > 0)
                    size = bytes;
            }
            return new VideoInfo(duration, height, codec) { Size = size };
        }
        // Metadata is optional. Playback must never wait for it or require ffprobe.
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException or
            InvalidOperationException or System.ComponentModel.Win32Exception or FormatException)
        { return null; }
    }

    private static string[] EncodeVideo(string path, PlaybackMode mode, params string[] inputOptions)
    {
        var (width, height, crf, rate, buffer, audio) = mode switch
        {
            PlaybackMode.Compatible => (1920, 1080, "19", "16M", "32M", "192k"),
            PlaybackMode.Compact => (854, 480, "24", "800k", "800k", "96k"),
            PlaybackMode.LowBandwidth => (854, 480, "26", "500k", "500k", "80k"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        return ["-nostdin", "-v", "error", "-progress", "pipe:1", "-protocol_whitelist", "file",
            .. inputOptions, "-i", path, "-map", "0:V:0", "-map", "0:a:0?", "-vf",
            $"scale=w='min(iw,{width})':h='min(ih,{height})':force_original_aspect_ratio=decrease:force_divisible_by=2:reset_sar=1,format=yuv420p",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", crf,
            "-maxrate", rate, "-bufsize", buffer, "-fpsmax", "30",
            "-c:a", "aac", "-b:a", audio, "-ar", "48000", "-ac", "2"];
    }

    internal static Task EncodeSegmentsAsync(string path, string folder, Action<long> encoded, CancellationToken ct,
        TimeSpan startPosition, TimeSpan lead)
    {
        // Input seeking skips the earlier movie without transcoding it. The
        // output timestamps (including out_time_us) then start at zero again.
        string[] seek = startPosition is { Ticks: > 0 } offset
            ? ["-ss", offset.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture)] : [];
        // Build a lead quickly, then pace at the playback rate. After a temporary
        // disk or CPU stall, catch up instead of permanently losing the buffer.
        string[] input = ["-readrate", "1", "-readrate_initial_burst",
            lead.TotalSeconds.ToString(CultureInfo.InvariantCulture), "-readrate_catchup", "1.5", .. seek];
        return MediaProcess.RunLinesAsync("ffmpeg", [.. EncodeVideo(path, PlaybackMode.LowBandwidth, input),
            "-force_key_frames", "expr:gte(t,n_forced*2)", "-sc_threshold", "0",
            "-f", "hls", "-hls_time", "2", "-hls_list_size", "0", "-hls_playlist_type", "event",
            "-hls_flags", "independent_segments+temp_file",
            "-hls_segment_filename", Path.Combine(folder, SegmentedVideo.SegmentPattern),
            Path.Combine(folder, SegmentedVideo.Playlist)], line =>
        {
            if (TryReadTime(line, out long us)) encoded(us);
        }, ct);
    }

    private static bool TryReadTime(string line, out long microseconds)
    {
        const string key = "out_time_us=";
        microseconds = 0;
        var text = line.AsSpan().Trim();
        return text.StartsWith(key, StringComparison.Ordinal)
            && long.TryParse(text[key.Length..], CultureInfo.InvariantCulture, out microseconds)
            && microseconds >= 0 && microseconds <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMicrosecond;
    }

    internal static async Task<Video> ConvertAsync(string path, string folder, PlaybackMode mode,
        TimeSpan? duration, IProgress<string> progress, CancellationToken ct)
    {
        var output = Path.Combine(folder, "tv.mp4");
        var label = mode == PlaybackMode.Compact ? "Preparing smaller MP4" : "Preparing compatible MP4";
        progress.Report(label + "…");
        await MediaProcess.RunLinesAsync("ffmpeg", [.. EncodeVideo(path, mode), "-movflags", "+faststart", output], line =>
        {
            if (duration is { TotalSeconds: > 0 } && TryReadTime(line, out var us))
                progress.Report($"{label} · {Math.Clamp(us / 1e6 / duration.Value.TotalSeconds, 0, 1):P0}");
        }, ct);
        return Video.Open(output);
    }

    internal static string[] DownloadArguments(Video page, string folder)
    {
        if (!page.IsPage) throw new ArgumentException("Expected a web video page.", nameof(page));
        // YouTube serves UHD video and audio separately. Keep the highest ranked
        // pair and let yt-dlp choose a lossless container for those codecs.
        string[] selection = page.IsYouTubePage
            ? ["-f", "bv*+ba/b"]
            : ["-f", "bv[ext=mp4][vcodec^=avc][height<=1080]+ba[ext=m4a]/b[ext=mp4]/b",
                "--merge-output-format", "mp4"];
        string[] runtime = page.IsYouTubePage && MediaProcess.Locate("node") is { } node
            ? ["--js-runtimes", "node:" + node] : [];
        string[] merger = MediaProcess.Locate("ffmpeg") is { } ffmpeg ? ["--ffmpeg-location", ffmpeg] : [];
        // Fetch one item locally. Sites often require headers or cookies the TV cannot send itself.
        return ["--ignore-config", "--no-plugin-dirs", "--no-playlist", "--playlist-items", "1",
            "--match-filters", "!is_live", "--no-cache-dir", "--no-warnings", "--newline", "--progress",
            "--progress-template", "download:bytes=%(progress._percent_str)s", "--progress-delta", "0.5",
            .. runtime, .. merger, .. selection, "--paths", folder, "-o", "video.%(ext)s", "--", page.Link!.AbsoluteUri];
    }

    internal static async Task<Video> DownloadAsync(Video page, string folder, IProgress<string> progress, CancellationToken ct)
    {
        if (page.IsYouTubePage && MediaProcess.Locate("ffmpeg") == null)
            throw new FileNotFoundException("Install FFmpeg to merge YouTube's highest-quality video and audio.");
        progress.Report(page.IsYouTubePage ? "Finding the highest quality…" : "Looking for the main video…");
        await MediaProcess.RunLinesAsync("yt-dlp", DownloadArguments(page, folder), line =>
        {
            if (line.StartsWith("bytes=")) progress.Report("Saving the video temporarily · " + line[6..].Trim());
        }, ct);
        var file = Directory.EnumerateFiles(folder, "video.*").SingleOrDefault(p => Path.GetFileNameWithoutExtension(p) == "video");
        if (file == null) throw new IOException("No playable video found. Try a direct video link instead.");
        return Video.Open(file);
    }
}
