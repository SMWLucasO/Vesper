using System.Diagnostics;
using System.Net;
using Vesper.Player;
using Vesper.Server;

namespace Vesper.Tests;

[Collection(nameof(MediaToolCollection))]
public sealed class AdaptiveEncoderTests
{
    [Fact]
    public void OneDecodeFeedsThreeSynchronizedEncodersWithoutResizingTheLadder()
    {
        const string input = @"C:\movies\4K & more\movie.webm";
        const string folder = @"C:\scratch folder";
        var args = MediaTools.AdaptiveArguments(input, folder, TimeSpan.FromSeconds(15.327), TimeSpan.FromMinutes(2));
        string[] Values(string flag) => args.Select((arg, index) => (arg, index))
            .Where(item => item.arg == flag).Select(item => args[item.index + 1]).ToArray();

        Assert.Equal([input], Values("-i"));
        Assert.Equal(["file"], Values("-protocol_whitelist"));
        Assert.Equal(["cuda"], Values("-hwaccel_output_format"));
        Assert.Equal(["15.327000"], Values("-ss"));
        Assert.True(Array.IndexOf(args, "-ss") < Array.IndexOf(args, "-i"));
        Assert.Equal(["120"], Values("-readrate_initial_burst"));
        var graph = Assert.Single(Values("-filter_complex"));
        Assert.Contains("min(iw,3840)", graph);
        Assert.Contains("min(ih,2160)", graph);
        Assert.EndsWith("split=3[v0][v1][v2]", graph);
        Assert.Equal(["2000k", "4500k", "10000k"], Values("-b:v"));
        Assert.Equal(Values("-b:v"), Values("-maxrate"));
        Assert.Equal(Enumerable.Repeat("hevc_nvenc", 3), Values("-c:v"));
        Assert.Equal(Enumerable.Repeat("aac", 3), Values("-c:a"));
        Assert.Equal(Enumerable.Repeat("expr:gte(t,n_forced*2)", 3), Values("-force_key_frames"));
        Assert.Equal(Enumerable.Repeat("1", 3), Values("-forced-idr"));
        Assert.Equal(Enumerable.Repeat("1", 3), Values("-no-scenecut"));
        Assert.Equal(Enumerable.Repeat("independent_segments+temp_file", 3), Values("-hls_flags"));
        Assert.Equal(Enumerable.Range(0, 3).Select(i => Path.Combine(folder, $"{i}", "part%08d.ts")),
            Values("-hls_segment_filename"));
        for (int i = 0; i < 3; i++)
            Assert.Contains(Path.Combine(folder, $"{i}", "video.m3u8"), args);
    }

    [Fact]
    public async Task CancelledRequestDoesNotCreateOutputs()
    {
        var target = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaTools.EncodeAdaptiveAsync(
            "unused.webm", target, _ => { }, new CancellationToken(true), TimeSpan.Zero, TimeSpan.FromMinutes(2)));
        Assert.False(Directory.Exists(target));
    }

    [NvencFact]
    public async Task SwitchingEverySegmentPreservesDecodableVideoAndAudio()
    {
        string input = Environment.GetEnvironmentVariable("VESPER_NVENC_TEST_CLIP")!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = limit.Token;
        var original = await MediaTools.ProbeAsync(input, ct);
        Assert.NotNull(original?.Duration);
        var duration = TimeSpan.FromSeconds(14.2);
        var start = original.Duration.Value - duration;
        Assert.True(start > TimeSpan.Zero);
        var folder = Directory.CreateTempSubdirectory("Vesper NVENC ");
        try
        {
            long progress = 0;
            await MediaTools.EncodeAdaptiveAsync(input, folder.FullName, us => progress = us, ct,
                start, TimeSpan.FromMinutes(2));
            Assert.InRange(progress, 13_900_000, 14_500_000);
            string Variant(int level, string file) => Path.Combine(folder.FullName, $"{level}", file);
            var playlist = await File.ReadAllTextAsync(Variant(0, "video.m3u8"), ct);
            Assert.Contains("#EXT-X-ENDLIST", playlist);
            Assert.Contains("#EXT-X-INDEPENDENT-SEGMENTS", playlist);
            for (int level = 1; level < 3; ++level)
                Assert.Equal(playlist, await File.ReadAllTextAsync(Variant(level, "video.m3u8"), ct));
            var parts = playlist.Split('\n', StringSplitOptions.TrimEntries)
                .Where(line => line.EndsWith(".ts", StringComparison.Ordinal)).ToArray();
            Assert.InRange(parts.Length, 7, 8);

            // Force a high/low/mid splice on every boundary, independent of
            // loopback speed. The server still rewrites the real TS counters.
            long expectedBytes = 0;
            for (int index = 0; index < parts.Length; ++index)
            {
                var name = $"part{index:D8}.ts";
                Assert.Equal(name, parts[index]);
                int selected = (index + 2) % 3;
                var bytes = await File.ReadAllBytesAsync(Variant(selected, name), ct);
                Assert.NotEmpty(bytes);
                expectedBytes += bytes.Length;
                for (int level = 0; level < 3; ++level)
                    if (level != selected) await File.WriteAllBytesAsync(Variant(level, name), bytes, ct);
            }

            var video = new SegmentedVideo(folder.FullName, Task.CompletedTask, adaptive: true);
            await using var server = await MediaServer.StartProgressiveAsync(video, false, IPAddress.Loopback, IPAddress.Loopback, ct);
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            string output = Path.Combine(folder.FullName, "switched.ts");
            await using (var stream = await client.GetStreamAsync(server.Url, ct))
            await using (var dest = File.Create(output))
                await stream.CopyToAsync(dest, ct);
            Assert.Equal(expectedBytes, new FileInfo(output).Length);
            var result = await MediaTools.ProbeAsync(output, ct);
            Assert.Equal("hevc", result?.Codec);
            Assert.Equal(original.Height, result!.Height);
            Assert.InRange(result.Duration!.Value.TotalSeconds, 13.9, 14.5);

            var decode = new ProcessStartInfo("ffmpeg.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                ArgumentList = { "-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file",
                    "-i", output, "-map", "0:V:0", "-map", "0:a:0", "-f", "null", "-" }
            };
            using var decoder = Process.Start(decode)!;
            var errors = decoder.StandardError.ReadToEndAsync();
            try { await decoder.WaitForExitAsync(ct); }
            finally
            {
                if (!decoder.HasExited)
                {
                    decoder.Kill(entireProcessTree: true);
                    await decoder.WaitForExitAsync();
                }
            }
            Assert.True(decoder.ExitCode == 0, await errors);
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class NvencFactAttribute : FactAttribute
    {
        public NvencFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VESPER_NVENC_TEST_CLIP")))
                Skip = "Requires NVIDIA HEVC NVENC, FFmpeg and VESPER_NVENC_TEST_CLIP pointing to a >15 s SDR clip with audio.";
        }
    }
}
