using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media;

namespace CaptureCheck;

// No playback device, recording or desktop capture. Both tracks are decoded
// from one local HTTP connection, and only a tiny color sample leaves FFmpeg.
internal static class DecodedStream
{
    public static async Task VerifyAsync(Uri url, Window pattern, Stopwatch clock, int seconds, int fps, bool moving, CancellationToken ct)
    {
        if (url.Scheme != "http" || !IPAddress.TryParse(url.Host, out var address) || !IPAddress.IsLoopback(address))
            throw new InvalidOperationException("CaptureCheck accepts only a local receiver.");
        var tool = Path.Combine(AppContext.BaseDirectory, "ffmpeg-screen.exe");
        var start = new ProcessStartInfo(File.Exists(tool) ? tool : "ffmpeg.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            UseShellExecute = false
        };
        // Avoid decoder frame threading, output resampling, and pipe buffering.
        // Keep initial probing enabled so the first IDR is actually decoded.
        string[] args = ["-nostdin", "-hide_banner", "-nostats", "-v", "info",
            "-threads:v", "1", "-flags:v", "+low_delay", "-analyzeduration", "120000", "-probesize", "200000",
            "-t", seconds.ToString(CultureInfo.InvariantCulture), "-i", url.AbsoluteUri,
            "-map", "0:v:0", "-vf", $"trim=end_frame={seconds * fps},crop=16:240:iw/4:0,scale=2:10:flags=area,format=rgb24,showinfo=checksum=0",
            "-fps_mode", "passthrough", "-threads:v", "1", "-flush_packets", "1", "-f", "rawvideo", "pipe:1",
            "-map", "0:a:0", "-af", "ashowinfo", "-f", "null", "-"];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var launched = clock.Elapsed;
        using var decoder = Process.Start(start)!;
        try
        {
            var timing = new Timing();
            var logs = timing.ReadAsync(decoder.StandardError, ct);
            var pixels = MeasureAsync(decoder.StandardOutput.BaseStream, pattern, clock, launched, moving, fps, ct);
            await Task.WhenAll(logs, pixels, decoder.WaitForExitAsync(ct));
            if (decoder.ExitCode != 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, timing.Diagnostics));
            timing.Verify(seconds, fps, await pixels);
        }
        finally
        {
            if (!decoder.HasExited) decoder.Kill(entireProcessTree: true);
            await decoder.WaitForExitAsync();
        }
    }

    private static async Task<int> MeasureAsync(Stream pipe, Window pattern, Stopwatch clock, TimeSpan launched, bool moving, int fps, CancellationToken ct)
    {
        using var changes = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // The narrow strip at x=80 DIPs samples background at y=14 and
        // the moving color patch at y=30. Neither intersects the clock.
        byte[] rgb = new byte[2 * 10 * 3];
        const int background = 3 * 6, marker = 7 * 6;
        byte[] previousMarker = new byte[3];
        List<double> samples = [];
        Task<TimeSpan>? sent = null;
        TimeSpan first = default, previous = default;
        double longestGap = 0;
        int frames = 0, motionChanges = 0;
        bool teal = false;
        try
        {
            while (true)
            {
                int n = await pipe.ReadAtLeastAsync(rgb, rgb.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                if (n == 0) break;
                if (n != rgb.Length) throw new InvalidDataException("Partial decoded video frame.");
                var now = clock.Elapsed;
                if (++frames == 1)
                {
                    first = now;
                    Console.WriteLine($"First decoded frame {now.TotalMilliseconds:F0} ms from start, {(now - launched).TotalMilliseconds:F0} ms from decoder launch.");
                }
                else
                {
                    longestGap = Math.Max(longestGap, (now - previous).TotalMilliseconds);
                    if (Math.Abs(previousMarker[0] - rgb[marker]) + Math.Abs(previousMarker[1] - rgb[marker + 1])
                        + Math.Abs(previousMarker[2] - rgb[marker + 2]) >= 12)
                        motionChanges++;
                }
                rgb.AsSpan(marker, 3).CopyTo(previousMarker);
                previous = now;

                int red = rgb[background], green = rgb[background + 1], blue = rgb[background + 2];
                bool purpleSample = blue > green + 30;
                bool tealSample = green > red + 50 && Math.Abs(blue - green) < 20;
                if (!purpleSample && !tealSample) continue;

                // One change in flight. Vary the delay independently of decoder
                // arrivals to avoid locking measurements to a segment boundary.
                if (sent is { IsCompleted: true } && tealSample != teal)
                {
                    samples.Add((now - await sent.ConfigureAwait(false)).TotalMilliseconds);
                    teal = tealSample;
                    sent = null;
                }
                if (sent == null && teal == tealSample)
                {
                    int delay = !moving && samples.Count == 0 ? 2400 : 210 + samples.Count * 173 % 690;
                    sent = ChangeAsync(pattern, clock, delay, teal ? Brushes.DarkSlateBlue : Brushes.Teal, changes.Token);
                }
            }
        }
        finally { changes.Cancel(); }
        Console.WriteLine($"Received {frames} frames in {(previous - first).TotalSeconds:F2}s from first to last. Longest gap {longestGap:F0} ms.");
        if (frames == 0) return 0; // Report FFmpeg diagnostics in the caller.
        if (moving) Console.WriteLine($"WPF motion patch changed on {motionChanges} of {frames - 1} frame transitions.");
        if (samples.Count < (fps == 60 ? 3 : 1)) throw new InvalidDataException("Too few decoded color transitions.");
        if (moving && motionChanges < frames / 10) throw new InvalidDataException("Decoded motion patch rarely changed.");
        samples.Sort();
        double median = (samples[(samples.Count - 1) / 2] + samples[samples.Count / 2]) / 2;
        Console.WriteLine($"WPF color change to local decode, {samples.Count} samples. Min {samples[0]:F0} ms, median {median:F0} ms, max {samples[^1]:F0} ms.");
        return frames;
    }

    private static async Task<TimeSpan> ChangeAsync(Window pattern, Stopwatch clock, int delay, Brush brush, CancellationToken ct)
    {
        await Task.Delay(delay, ct).ConfigureAwait(false);
        return await pattern.Dispatcher.InvokeAsync(() =>
        {
            pattern.Background = brush;
            return clock.Elapsed;
        }, System.Windows.Threading.DispatcherPriority.Normal, ct).Task.ConfigureAwait(false);
    }

    private sealed class Timing
    {
        private readonly List<double> _video = [], _audio = [];
        private int _samples, _lastPacketSamples;
        private string? _videoInput, _audioInput;
        public readonly Queue<string> Diagnostics = new();

        public async Task ReadAsync(StreamReader log, CancellationToken ct)
        {
            while (await log.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.Contains("showinfo_"))
                {
                    if (!line.Contains("pts_time:")) continue;
                    double time = double.Parse(Field(line, "pts_time:"), CultureInfo.InvariantCulture);
                    if (line.Contains("ashowinfo_"))
                    {
                        _audio.Add(time);
                        _lastPacketSamples = int.Parse(Field(line, "nb_samples:"), CultureInfo.InvariantCulture);
                        _samples += _lastPacketSamples;
                    }
                    else _video.Add(time);
                    continue;
                }
                if (line.Contains("Stream #0:") && line.Contains("Video: h264")) _videoInput ??= line;
                if (line.Contains("Stream #0:") && line.Contains("Audio: aac")) _audioInput ??= line;
                Diagnostics.Enqueue(line);
                if (Diagnostics.Count > 16) Diagnostics.Dequeue();
            }
        }

        private static ReadOnlySpan<char> Field(string line, string key)
        {
            var value = line.AsSpan(line.IndexOf(key, StringComparison.Ordinal) + key.Length).TrimStart();
            int space = value.IndexOf(' ');
            return space < 0 ? value : value[..space];
        }

        public void Verify(int seconds, int fps, int received)
        {
            Console.WriteLine(_videoInput?.Trim());
            Console.WriteLine(_audioInput?.Trim());
            if (_videoInput == null || !_videoInput.Contains("1920x1080") ||
                _audioInput == null || !_audioInput.Contains("48000 Hz, stereo"))
                throw new InvalidDataException("Expected 1080p H.264 and 48 kHz stereo AAC.");
            if (_video.Count < 2 || _audio.Count < 2 || received != _video.Count)
                throw new InvalidDataException($"Received {received} frames with {_video.Count} video and {_audio.Count} audio timestamps. " +
                    $"Video range {_video.FirstOrDefault()}–{_video.LastOrDefault()}s.");
            double videoSeconds = _video[^1] - _video[0] + 1d / fps;
            double audioSeconds = _samples / 48000d;
            double startSkew = _audio[0] - _video[0];
            double endSkew = _audio[^1] + _lastPacketSamples / 48000d - (_video[^1] + 1d / fps);
            double rate = (_video.Count - 1) / (_video[^1] - _video[0]);
            Console.WriteLine($"Decoded {rate:F2} fps across {videoSeconds:F3}s and {_samples} stereo frames across {audioSeconds:F3}s. Audio minus video at start/end {startSkew * 1000:F1}/{endSkew * 1000:F1} ms.");
            if (Math.Abs(rate - fps) > 0.5 || Math.Abs(videoSeconds - seconds) > 0.2 || Math.Abs(audioSeconds - seconds) > 0.2)
                throw new InvalidDataException($"Expected continuous {fps} fps video and audio for {seconds}s.");
            if (Math.Abs(startSkew) > 0.1 || Math.Abs(endSkew) > 0.1)
                throw new InvalidDataException("Audio and video timestamp ranges differ by more than 100 ms.");
            if (Math.Abs(startSkew - endSkew) > 0.05)
                throw new InvalidDataException("Audio and video timestamp drift exceeds 50 ms.");
            CheckIntervals(_video, 1d / fps);
            CheckIntervals(_audio, 1024d / 48000);
        }

        private static void CheckIntervals(List<double> times, double step)
        {
            for (int i = 1; i < times.Count; i++)
                if (Math.Abs(times[i] - times[i - 1] - step) > 0.001)
                    throw new InvalidDataException($"Timestamp jump between {times[i - 1]:F4}s and {times[i]:F4}s.");
        }
    }
}
