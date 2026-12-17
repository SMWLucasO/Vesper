using System.Globalization;
using Vesper.Server;

namespace Vesper.Player;

public static partial class MediaTools
{
    internal static async Task EncodeAdaptiveAsync(string path, string folder, Action<long> encoded, CancellationToken ct,
        TimeSpan startPosition, TimeSpan lead)
    {
        ct.ThrowIfCancellationRequested();
        var args = AdaptiveArguments(path, folder, startPosition, lead);
        for (int i = 0; i < SegmentedVideo.AdaptiveRatesKbps.Length; i++)
            Directory.CreateDirectory(Path.Combine(folder, i.ToString(CultureInfo.InvariantCulture)));

        try
        {
            await MediaProcess.RunLinesAsync("ffmpeg", args, line =>
            {
                if (TryReadTime(line, out long us)) encoded(us);
            }, ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (!ct.IsCancellationRequested && !File.Exists(Path.Combine(folder, "0", "part00000000.ts")))
        {
            throw new IOException("Adaptive encoding couldn’t start. Check the NVIDIA driver and install FFmpeg with CUDA " +
                "and HEVC NVENC support, or use Direct play. " + ex.Message, ex);
        }
    }

    internal static string[] AdaptiveArguments(string path, string folder, TimeSpan startPosition, TimeSpan lead)
    {
        var rates = SegmentedVideo.AdaptiveRatesKbps;
        var labels = Enumerable.Range(0, rates.Length).Select(i => $"[v{i}]").ToArray();
        string[] seek = startPosition > TimeSpan.Zero
            ? ["-ss", startPosition.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture)] : [];
        // Decode and normalize the SDR frames once on the GPU. A separate CUDA
        // frame pool keeps the three encoders from exhausting the decoder pool.
        var graph = "[0:V:0]scale_cuda=w='min(iw,3840)':h='min(ih,2160)':force_original_aspect_ratio=decrease:" +
            $"force_divisible_by=2:format=nv12:passthrough=0,split={rates.Length}{string.Concat(labels)}";
        List<string> args =
        [
            "-nostdin", "-v", "error", "-progress", "pipe:1", "-protocol_whitelist", "file",
            "-readrate", "1", "-readrate_initial_burst", lead.TotalSeconds.ToString(CultureInfo.InvariantCulture),
            "-readrate_catchup", "1.5", "-hwaccel", "cuda", "-hwaccel_output_format", "cuda",
            .. seek, "-i", path, "-filter_complex", graph
        ];
        for (int i = 0; i < rates.Length; i++)
        {
            string rate = rates[i].ToString(CultureInfo.InvariantCulture) + "k";
            string output = Path.Combine(folder, i.ToString(CultureInfo.InvariantCulture));
            // Each output shares the same audio input, timebase and forced IDR
            // boundaries. Keep B-frame placement independent of the bitrate.
            args.AddRange([
                "-map", labels[i], "-map", "0:a:0?",
                "-c:v", "hevc_nvenc", "-preset", "p4", "-tune", "hq", "-profile:v", "main", "-tag:v", "hvc1",
                "-rc", "cbr", "-b:v", rate, "-maxrate", rate, "-bufsize", rate, "-strict_gop", "1",
                "-no-scenecut", "1", "-forced-idr", "1", "-flags:v", "+cgop", "-g", "240",
                "-bf", "2", "-b_adapt", "0", "-rc-lookahead", "0", "-force_key_frames", "expr:gte(t,n_forced*2)",
                "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-ar", "48000",
                "-f", "hls", "-hls_time", "2", "-hls_list_size", "0", "-hls_playlist_type", "event",
                "-hls_segment_type", "mpegts", "-hls_flags", "independent_segments+temp_file",
                "-hls_segment_filename", Path.Combine(output, SegmentedVideo.SegmentPattern),
                Path.Combine(output, SegmentedVideo.Playlist)
            ]);
        }
        return args.ToArray();
    }
}
