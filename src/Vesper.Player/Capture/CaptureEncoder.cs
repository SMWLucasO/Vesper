using System.Globalization;
using Vesper.Core;
using Vesper.Server;

namespace Vesper.Player;

/// <summary>FFmpeg's average output frame rate since launch, independent of the receiver's display.</summary>
internal sealed class CaptureTelemetry
{
    private double fps;
    private volatile string? encoder;
    public string? Encoder => encoder;
    public double? FramesPerSecond => Volatile.Read(ref fps) is > 0 and var value ? value : null;

    public void Begin(bool hardware)
    {
        Volatile.Write(ref fps, 0);
        encoder = hardware ? "NVENC" : "CPU";
    }

    public void Observe(string line)
    {
        if (line.StartsWith("fps=", StringComparison.Ordinal) &&
            double.TryParse(line.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out double rate) &&
            double.IsFinite(rate) && rate > 0)
            Volatile.Write(ref fps, rate);
    }
}

public static partial class MediaTools
{
    // Older Cast receivers are limited to 1080p30. DLNA live capture uses
    // level 4.2, keeping 60 fps even when a slide or video is stationary.
    public static int CaptureFrameRate(ReceiverKind receiver) => receiver == ReceiverKind.Dlna ? 60 : 30;

    internal static string[] CaptureArguments(CaptureTarget target, string? hlsFolder, bool hardware)
    {
        target.Validate();
        bool direct = hlsFolder == null;
        int fps = CaptureFrameRate(direct ? ReceiverKind.Dlna : ReceiverKind.Cast);
        // Keep D3D11 textures on the GPU. Never select by title, screen
        // rectangle or a default monitor if the original window disappears.
        string selector = target.Kind == CaptureKind.Window ? "hwnd" : "hmonitor";
        string handle = ((nuint)target.Handle).ToString(CultureInfo.InvariantCulture);
        string graph = $"gfxcapture={selector}={handle}:display_border=1:capture_cursor=1:max_framerate={fps}:dup_frames=1" +
            ":width=1920:height=1080:resize_mode=scale_aspect,setpts=PTS-STARTPTS" +
            (hardware ? "" : ",hwdownload,format=bgra,format=yuv420p") + "[picture]";
        string[] encoder = hardware
            ? ["-c:v", "h264_nvenc", "-preset", "p3", "-tune", "ull", "-rc", "vbr",
               "-zerolatency", "1", "-forced-idr", "1", "-delay", "0", "-rc-lookahead", "0"]
            : ["-c:v", "libx264", "-preset", direct ? "superfast" : "veryfast", "-tune", "zerolatency",
               "-sc_threshold", "0", "-x264-params", "repeat-headers=1"];
        // Use the same stream layout with audio off. No WASAPI client is
        // opened for the clocked silent source.
        string[] audio = target.IncludeAudio
            ? ["-f", "s16le", "-ar", "48000", "-ac", "2", "-probesize", "32", "-analyzeduration", "0", "-i", "pipe:0"]
            : ["-re", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo"];
        string[] delivery = direct
            ? ["-f", "mpegts", "-mpegts_flags", "+resend_headers", "-muxdelay", "0", "-muxpreload", "0",
               "-max_interleave_delta", "1000", "-flush_packets", "1", "pipe:1"]
            : ["-f", "hls", "-hls_time", "1", "-hls_list_size", "8", "-hls_delete_threshold", "4",
               "-hls_flags", "temp_file+delete_segments+independent_segments",
               "-hls_segment_filename", Path.Combine(hlsFolder!, SegmentedVideo.SegmentPattern),
               Path.Combine(hlsFolder!, SegmentedVideo.Playlist)];

        return [
            "-nostdin", "-v", "error", "-progress", "pipe:2", .. audio,
            "-filter_complex", graph, "-map", "[picture]", "-map", "0:a", .. encoder,
            "-r:v", fps.ToString(CultureInfo.InvariantCulture), "-fps_mode:v", "cfr",
            "-b:v", direct ? "10M" : "6M", "-maxrate", direct ? "13M" : "8M",
            "-bufsize", direct ? "1M" : "4M", "-profile:v", "high", "-level:v", direct ? "4.2" : "4.1",
            "-g", direct ? "15" : "30", "-bf", "0",
            "-force_key_frames", direct ? "expr:gte(t,n_forced*0.25)" : "expr:gte(t,n_forced)",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-ac", "2", .. delivery
        ];
    }

    internal static async Task CaptureAsync(CaptureTarget target, string? hlsFolder, LiveTransport? live,
        CaptureTelemetry telemetry, IProgress<string> progress, CancellationToken ct)
    {
        try
        {
            await StartEncoderAsync(target, hlsFolder, live, telemetry, progress, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            throw new IOException("Screen sharing ended. Check that the selected screen or window is still available.");
        }
        catch (Exception ex)
        {
            // Release a pending Play or a blocked GET even on initialization failure.
            live?.Complete(ex);
            throw;
        }
    }

    private static async Task StartEncoderAsync(CaptureTarget target, string? hlsFolder, LiveTransport? live,
        CaptureTelemetry telemetry, IProgress<string> progress, CancellationToken ct)
    {
        // Retrying after a receiver has seen a frame would reset the clock
        // and mix two independent MPEG transport streams on one connection.
        bool Published() => live?.HasData ?? (File.Exists(Path.Combine(hlsFolder!, SegmentedVideo.Playlist)) ||
            File.Exists(Path.Combine(hlsFolder!, "part00000000.ts")));

        try
        {
            await EncodeAsync(hardware: true).ConfigureAwait(false);
        }
        catch (IOException) when (!ct.IsCancellationRequested && !Published())
        {
            target.EnsureAvailable(starting: true);
            progress.Report("Trying screen sharing with the CPU…");
            try { await EncodeAsync(hardware: false).ConfigureAwait(false); }
            catch (IOException ex) when (!ct.IsCancellationRequested)
            {
                throw new IOException("Couldn’t start sharing. Restore the selected window and check that FFmpeg supports " +
                    "gfxcapture with hwnd, hmonitor and dup_frames. " + ex.Message, ex);
            }
        }

        async Task EncodeAsync(bool hardware)
        {
            ct.ThrowIfCancellationRequested();
            target.EnsureAvailable(starting: true);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            long last = -1;
            IOException? closed = null;
            telemetry.Begin(hardware);
            void ObserveProgress(string line)
            {
                telemetry.Observe(line);
                if (!TryReadTime(line, out long us) || us <= last || timeout.IsCancellationRequested) return;
                last = us;
                timeout.CancelAfter(TimeSpan.FromSeconds(9));
                try { target.EnsureAvailable(starting: false); }
                catch (IOException ex)
                {
                    closed = ex;
                    timeout.Cancel();
                }
            }

            try
            {
                await MediaProcess.RunAsync("ffmpeg", CaptureArguments(target, hlsFolder, hardware),
                    output => live != null ? live.PumpAsync(output.BaseStream, timeout.Token)
                        : output.BaseStream.CopyToAsync(Stream.Null, timeout.Token),
                    timeout.Token, target, ObserveProgress).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                if (closed != null) throw closed;
                throw new TimeoutException("Screen capture stopped responding. Keep the source visible and try again.");
            }
        }
    }
}
