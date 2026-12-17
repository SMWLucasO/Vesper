using System.Diagnostics;
using System.Runtime.InteropServices;
using Vesper.Player;
using Xunit.Abstractions;

namespace Vesper.Tests;

[Collection(nameof(MediaToolCollection))]
public sealed class CaptureEncodingTests(ITestOutputHelper log)
{
    private sealed class ScreenEncoderFactAttribute : FactAttribute
    {
        public ScreenEncoderFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VESPER_SCREEN_FFMPEG") is not { } path ||
                !Path.IsPathFullyQualified(path) || !File.Exists(path))
                Skip = "Set VESPER_SCREEN_FFMPEG to the full path of a screen-sharing FFmpeg build.";
        }
    }

    [ScreenEncoderFact]
    public async Task LiveGainSurvivesAacAndMpegTsRoundTrip()
    {
        // Use the real screen audio and transport options with a finite black
        // picture. No desktop, microphone, speakers or network devices involved.
        var target = new CaptureTarget(CaptureKind.Monitor, 1, 0, "Synthetic", true);
        var encode = MediaTools.CaptureArguments(target, null, hardware: false);
        int graph = Array.IndexOf(encode, "-filter_complex");
        Assert.True(graph >= 0);
        encode[graph + 1] = "color=black:s=160x90:r=60:d=3[picture]";
        Assert.DoesNotContain(encode, arg => arg.Contains("gfxcapture"));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        byte[] ts = await FilterAsync(encode, GeneratePcm(target.Volume), limit.Token);
        byte[] decoded = await FilterAsync(["-v", "error", "-f", "mpegts", "-i", "pipe:0",
            "-map", "0:a", "-f", "s16le", "pipe:1"], ts, limit.Token);
        Assert.InRange(decoded.Length, 3 * 48000 * 4, (3 * 48000 + 3072) * 4);

        for (int channel = 0; channel < 2; channel++)
        {
            double baseline = Rms(0, channel);
            double gainDb = 20 * Math.Log10(Rms(1, channel) / baseline);
            double limited = Rms(2, channel);
            log.WriteLine($"Channel {channel + 1}: {baseline:F1} RMS, gain {gainDb:F2} dB, limited RMS {limited:F1}");
            Assert.InRange(baseline, 500, 620);
            Assert.InRange(gainDb, 11.6, 12.4);
            Assert.InRange(limited, 19_000, 22_000);
        }

        double Rms(int second, int channel)
        {
            // Stay clear of AAC priming, the gain transition and end padding.
            var samples = MemoryMarshal.Cast<byte, short>(decoded);
            double sum = 0;
            for (int i = 12_000; i < 36_000; i++)
            {
                double value = samples[(second * 48_000 + i) * 2 + channel];
                sum += value * value;
            }
            return Math.Sqrt(sum / 24_000);
        }
    }

    private static byte[] GeneratePcm(CaptureVolume volume)
    {
        using var output = new MemoryStream();
        var pcm = new CaptureAudio.PcmOutput(output, 480, default, volume);
        var packet = new short[960];
        var handle = GCHandle.Alloc(packet, GCHandleType.Pinned);
        try
        {
            foreach (int db in new[] { 0, 12, 24 })
            {
                volume.BoostDb = db;
                int amplitude = db == 24 ? 24_000 : 800;
                for (int i = 0; i < 480; i++)
                    packet[2 * i] = packet[2 * i + 1] = (short)(amplitude * Math.Sin(Math.PI * i / 24));
                for (int i = 0; i < 100; i++)
                {
                    pcm.CopyPacket(handle.AddrOfPinnedObject(), 480, false);
                    pcm.WritePacket(480);
                }
            }
        }
        finally { handle.Free(); }
        return output.ToArray();
    }

    private static async Task<byte[]> FilterAsync(string[] args, byte[] input, CancellationToken ct)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("VESPER_SCREEN_FFMPEG")!)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var child = Process.Start(start)!;
        using var output = new MemoryStream();
        try
        {
            var errors = child.StandardError.ReadToEndAsync(ct);
            var drain = child.StandardOutput.BaseStream.CopyToAsync(output, ct);
            await child.StandardInput.BaseStream.WriteAsync(input, ct);
            child.StandardInput.Close();
            await Task.WhenAll(drain, child.WaitForExitAsync(ct));
            Assert.True(child.ExitCode == 0, await errors);
            return output.ToArray();
        }
        finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
    }
}
