using Vesper.Core;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class SourceTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("8.8.8.8")]
    [InlineData("10.2")]
    [InlineData("172.32.0.1")]
    [InlineData("192.168.01.4")]
    [InlineData("10.0.1.1:8009")]
    [InlineData("239.2.3.4")]
    public void RejectsNonLanOrAmbiguousAddresses(string input) =>
        Assert.False(Network.TryParseLocal(input, out _));

    [Theory]
    [InlineData("10.10.32.1")]
    [InlineData("192.168.1.14")]
    [InlineData("172.26.7.44")]
    public void AcceptsLocalAddresses(string input) =>
        Assert.True(Network.TryParseLocal(input, out _));

    [Theory]
    [InlineData("file:///C:/Passwords.mp4")]
    [InlineData("javascript:alert()")]
    [InlineData("https://user:password@video.test/")]
    [InlineData("--exec some.exe")]
    public void BlocksNonWebLinks(string text) => Assert.Throws<ArgumentException>(() => Video.FromLink(text));

    [Fact]
    public void PageLinksGetExtracted() => Assert.True(Video.FromLink("https://example.net/watch?v=42").IsPage);

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=xOvu3VaAXPA&list=sample", true)]
    [InlineData("https://YOUTU.BE/xOvu3VaAXPA", true)]
    [InlineData("https://youtube.com/watch?v=xOvu3VaAXPA", true)]
    [InlineData("https://m.youtube.com/watch?v=xOvu3VaAXPA", true)]
    [InlineData("https://www.youtube-nocookie.com/embed/xOvu3VaAXPA", true)]
    [InlineData("https://notyoutube.com/watch?v=xOvu3VaAXPA", false)]
    [InlineData("https://youtube.com.example.org/watch?v=xOvu3VaAXPA", false)]
    public void YouTubeRequestsTheBestPairWithoutForcingAnMp4OrAResolutionLimit(string url, bool youtube)
    {
        var page = Video.FromLink(url);
        Assert.Equal(youtube, page.IsYouTubePage);
        var args = MediaTools.DownloadArguments(page, Path.GetTempPath());
        Assert.Contains("--no-playlist", args);
        Assert.Equal("--", args[^2]);
        Assert.Equal(page.Link!.AbsoluteUri, args[^1]);
        string format = args[Array.IndexOf(args, "-f") + 1];
        if (youtube)
        {
            Assert.Equal("bv*+ba/b", format);
            Assert.DoesNotContain("--merge-output-format", args);
            Assert.DoesNotContain("--recode-video", args);
        }
        else Assert.Contains("vcodec^=avc", format);
    }

    [Fact]
    public void DirectVideoIsNeverSentToThePageDownloader()
    {
        var item = Video.FromLink("https://www.youtube.com/video.webm");
        Assert.False(item.IsYouTubePage);
        Assert.Throws<ArgumentException>(() => MediaTools.DownloadArguments(item, Path.GetTempPath()));
    }

    [Theory]
    [InlineData("https://example.net/movie.mp4", false)]
    [InlineData("https://example.net/watch", false)]
    [InlineData("https://youtu.be/fixture", true)]
    public void AdaptiveStreamingRequiresSupportedInputAndReceiver(string url, bool adaptive)
    {
        var source = Video.FromLink(url);
        Assert.True(PlaybackMode.Direct.SupportsSource(source));
        Assert.False(PlaybackMode.Compatible.SupportsSource(source));
        Assert.Equal(adaptive, PlaybackMode.Adaptive4K.SupportsSource(source));
        Assert.True(PlaybackMode.Adaptive4K.SupportsReceiver(ReceiverKind.Dlna));
        Assert.False(PlaybackMode.Adaptive4K.SupportsReceiver(ReceiverKind.Cast));
    }

    [Fact]
    public void LiveSharingOnlyOffersDirectPlay()
    {
        var capture = Video.FromCapture(new CaptureTarget(CaptureKind.Monitor, 1, 0, "Display", false));
        var available = Enum.GetValues<PlaybackMode>().Where(mode => mode.SupportsSource(capture));
        Assert.Equal(PlaybackMode.Direct, Assert.Single(available));
    }
}
