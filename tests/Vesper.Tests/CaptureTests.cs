using Vesper.Core;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class CaptureTests
{
    [Fact]
    public void FrameRateComesFromTheEncoderAndResetsOnFallback()
    {
        var stats = new CaptureTelemetry();
        stats.Begin(hardware: true);
        stats.Observe("fps=0.00");
        Assert.Null(stats.FramesPerSecond);
        stats.Observe("fps=59.93");
        stats.Observe("speed=1.0x");
        stats.Observe("fps=Infinity");
        Assert.Equal(59.93, stats.FramesPerSecond);
        Assert.Equal("NVENC", stats.Encoder);
        stats.Begin(hardware: false);
        Assert.Null(stats.FramesPerSecond);
        Assert.Equal("CPU", stats.Encoder);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void DirectScreenStreamHasNoSegmentOrFrameReorderDelay(bool hardware, bool sound)
    {
        var target = new CaptureTarget(CaptureKind.Window, 52534, 385, "Editor", sound);
        var args = MediaTools.CaptureArguments(target, null, hardware);
        string Option(string name)
        {
            int i = Array.IndexOf(args, name);
            Assert.True(i >= 0, name);
            return args[i + 1];
        }
        Assert.Equal(60, MediaTools.CaptureFrameRate(ReceiverKind.Dlna));
        Assert.Equal(30, MediaTools.CaptureFrameRate(ReceiverKind.Cast));
        Assert.Contains("max_framerate=60", Option("-filter_complex"));
        Assert.Equal("60", Option("-r:v"));
        Assert.Equal("cfr", Option("-fps_mode:v"));
        Assert.Contains("width=1920:height=1080", Option("-filter_complex"));
        Assert.Equal("4.2", Option("-level:v"));
        Assert.Equal("15", Option("-g"));
        Assert.Equal("0", Option("-bf"));
        Assert.Equal("0", Option("-muxdelay"));
        Assert.Equal("0", Option("-muxpreload"));
        Assert.Equal("1", Option("-flush_packets"));
        Assert.Equal("aac", Option("-c:a"));
        Assert.Equal(sound, args.Contains("pipe:0"));
        Assert.Equal("pipe:2", Option("-progress"));
        Assert.Equal("+resend_headers", Option("-mpegts_flags"));
        Assert.DoesNotContain("hls", args);
        Assert.Equal("mpegts", args[Array.LastIndexOf(args, "-f") + 1]);
        Assert.Equal("pipe:1", args[^1]);
        if (hardware)
        {
            Assert.Equal("ull", Option("-tune"));
            Assert.Equal("1", Option("-forced-idr"));
            Assert.Equal("0", Option("-delay"));
        }
        else Assert.Contains("repeat-headers=1", args);
    }

    [Fact]
    public void LiveReceiverMayKeepItsClockAtZero()
    {
        var playing = new PlayerUpdate(new(PlaybackState.Playing, TimeSpan.Zero), 65536, false);
        Assert.True(playing.IsStarting);
        Assert.False((playing with { IsLive = true }).IsStarting);
        Assert.True((playing with { IsLive = true, BytesSent = 0 }).IsStarting);
    }

    [Theory]
    [InlineData(CaptureKind.Monitor, 0, 0)]
    [InlineData(CaptureKind.Monitor, 1, 4)]
    [InlineData(CaptureKind.Window, 0, 4)]
    [InlineData(CaptureKind.Window, 1, 0)]
    [InlineData((CaptureKind)3, 5, 6)]
    public void RequiresAnExplicitSourceAndAnUnambiguousAudioScope(CaptureKind kind, int handle, int pid)
    {
        var target = new CaptureTarget(kind, handle, (uint)pid, "test", true);
        Assert.Throws<ArgumentException>(() => Video.FromCapture(target));
        Assert.Throws<ArgumentException>(() => MediaTools.CaptureArguments(target, "unused", true));
    }

    [Theory]
    [InlineData(CaptureKind.Window, true, true)]
    [InlineData(CaptureKind.Window, false, false)]
    [InlineData(CaptureKind.Monitor, false, true)]
    [InlineData(CaptureKind.Monitor, true, false)]
    public void UsesOnlyTheSelectedHandleAndABoundedLivePlaylist(CaptureKind kind, bool sound, bool hardware)
    {
        const string caption = "Private report: .* | file, ' -i other.mp4";
        var target = new CaptureTarget(kind, 875436, kind == CaptureKind.Window ? 675u : 0u, caption, sound);
        var source = Video.FromCapture(target);
        Assert.Equal(target, source.Capture);
        Assert.Equal(caption, source.Title);
        Assert.Null(source.Link);
        Assert.Null(source.FilePath);
        Assert.False(source.IsPage);
        var args = MediaTools.CaptureArguments(target, "folder with spaces", hardware);
        string Option(string name) => args[Array.IndexOf(args, name) + 1];
        string filter = Option("-filter_complex");
        Assert.StartsWith(kind == CaptureKind.Window ? "gfxcapture=hwnd=875436:" : "gfxcapture=hmonitor=875436:", filter);
        Assert.DoesNotContain("window_title", filter);
        Assert.DoesNotContain("monitor_idx", filter);
        Assert.Contains("display_border=1", filter);
        Assert.Contains("dup_frames=1", filter);
        Assert.Contains("resize_mode=scale_aspect", filter);
        Assert.DoesNotContain(args, arg => arg.Contains("Private"));
        Assert.Equal(sound, args.Contains("pipe:0"));
        Assert.Equal(!hardware, filter.Contains("hwdownload"));
        Assert.Equal(hardware ? "h264_nvenc" : "libx264", Option("-c:v"));
        Assert.Equal("1", Option("-hls_time"));
        Assert.Equal("8", Option("-hls_list_size"));
        Assert.Contains("delete_segments", Option("-hls_flags"));
        Assert.Contains("temp_file", Option("-hls_flags"));
        Assert.Equal(Path.Combine("folder with spaces", "video.m3u8"), args[^1]);
    }
}
