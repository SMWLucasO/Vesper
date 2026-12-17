using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Vesper.Core;
using Vesper.Player;

namespace Vesper.Tests;

// Keep real codecs and their asynchronous stdin/stdout pipes off competing
// test workers. A slow runner can otherwise exhaust the probe timeout.
[CollectionDefinition(nameof(MediaToolCollection), DisableParallelization = true)]
public sealed class MediaToolCollection;

[Collection(nameof(MediaToolCollection))]
public sealed class MediaToolTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Vesper-Tests-");
    private readonly FakeTv tv = new();
    private readonly IProgress<string> progress = new Progress<string>();

    [MediaToolFact]
    public async Task LocalToolsProvidePreviewAndPlayableCompatibilityCopy()
    {
        string file = Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")!;
        var info = await MediaTools.ProbeAsync(file, default);
        Assert.NotNull(info);
        Assert.Equal(new FileInfo(file).Length, info.Size);
        Assert.True(info.Duration > TimeSpan.Zero);
        var preview = await MediaTools.PreviewAsync(file, info.Duration, default);
        Assert.True(preview is [0xff, 0xd8, .., 0xff, 0xd9]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var player = await Playback.StartAsync(tv, tv.Device, Video.Open(file), PlaybackMode.Compatible, progress, timeout.Token);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var bytes = await http.GetByteArrayAsync(player.Source.Url);
        var copy = Path.Combine(folder.FullName, "copy.mp4");
        await File.WriteAllBytesAsync(copy, bytes);
        var converted = await MediaTools.ProbeAsync(copy, default);
        Assert.Equal("h264", converted?.Codec);
        Assert.InRange(converted!.Height, 2, 1080);
        await using var smaller = await Playback.StartAsync(tv, tv.Device, Video.Open(file), PlaybackMode.Compact, progress, timeout.Token);
        Assert.False(smaller.Source.IsProgressive);
        Assert.Equal("video/mp4", smaller.Source.ContentType);
        Assert.True(smaller.Source.Length > 0);
        var smallCopy = Path.Combine(folder.FullName, "small.mp4");
        await File.WriteAllBytesAsync(smallCopy, await http.GetByteArrayAsync(smaller.Source.Url));
        var low = await MediaTools.ProbeAsync(smallCopy, default);
        Assert.Equal("h264", low?.Codec);
        Assert.InRange(low!.Height, 2, 480);
    }

    [MediaToolFact]
    public async Task ContinuousTsAndCastPlaylistBothProduceCompleteDecodableVideo()
    {
        string file = Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")!;
        var original = await MediaTools.ProbeAsync(file, default);
        Assert.NotNull(original?.Duration);
        tv.TransportType = "video/mp2ts";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        foreach (var kind in new[] { ReceiverKind.Dlna, ReceiverKind.Cast })
        {
            await using var player = await Playback.StartAsync(tv, tv.Device with { Kind = kind },
                Video.Open(file), PlaybackMode.LowBandwidth, progress, timeout.Token, original.Duration);
            Assert.True(player.Source.IsProgressive);
            Assert.Null(player.Source.Length);
            Assert.Equal(original.Duration, player.Source.Duration);
            Assert.Equal(Path.GetFileName(file), player.Source.Title);
            var url = player.Source.Url;
            string copy = Path.Combine(folder.FullName, kind + ".ts");
            await using (var output = File.Create(copy))
            {
                if (kind == ReceiverKind.Dlna)
                {
                    Assert.Equal("video/mp2ts", player.Source.ContentType);
                    using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    Assert.Equal(player.Source.ContentType, response.Content.Headers.ContentType?.MediaType);
                    await response.Content.CopyToAsync(output, timeout.Token);
                }
                else
                {
                    Assert.Equal("application/vnd.apple.mpegurl", player.Source.ContentType);
                    int next = 0;
                    while (true)
                    {
                        var playlist = await http.GetStringAsync(url, timeout.Token);
                        Assert.Contains("#EXT-X-PLAYLIST-TYPE:EVENT", playlist);
                        var parts = playlist.Split('\n', StringSplitOptions.TrimEntries)
                            .Where(line => line.EndsWith(".ts", StringComparison.Ordinal)).ToArray();
                        Assert.NotEmpty(parts);
                        for (; next < parts.Length; next++)
                        {
                            Assert.Equal($"part{next:D8}.ts", parts[next]);
                            using var part = await http.GetAsync(new Uri(url, parts[next]), timeout.Token);
                            Assert.Equal("video/mp2t", part.Content.Headers.ContentType?.MediaType);
                            await part.Content.CopyToAsync(output, timeout.Token);
                        }
                        if (playlist.Contains("#EXT-X-ENDLIST")) break;
                        await Task.Delay(50, timeout.Token);
                    }
                }
            }
            var converted = await MediaTools.ProbeAsync(copy, timeout.Token);
            Assert.Equal("h264", converted?.Codec);
            Assert.InRange(converted!.Height, 2, 480);
            Assert.True((converted.Duration - original.Duration)?.Duration() < TimeSpan.FromSeconds(0.3));
            Assert.Equal(new FileInfo(copy).Length, player.BytesSent);
            Assert.True(player.PreparedThrough > TimeSpan.Zero);
            Assert.Equal(1, tv.TransportQueries);
        }
    }

    [MediaToolFact]
    public async Task UnreadableInputFailsBeforeTheReceiverIsContacted()
    {
        string file = Path.Combine(folder.FullName, "broken.mkv");
        await File.WriteAllTextAsync(file, "Invalid media");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Assert.ThrowsAsync<IOException>(() => Playback.StartAsync(tv, tv.Device, Video.Open(file),
            PlaybackMode.LowBandwidth, progress, timeout.Token));
        Assert.Null(tv.Source);
        File.Delete(file);
    }

    [MediaToolFact]
    public async Task ExtractsVideoFromLocalPageWithoutBrowser()
    {
        string file = Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")!;
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseSockets().UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var site = builder.Build();
        site.Run(async ctx =>
        {
            if (ctx.Request.Path == "/clip.mp4")
            {
                ctx.Response.ContentType = "video/mp4";
                ctx.Response.ContentLength = new FileInfo(file).Length;
                await ctx.Response.SendFileAsync(file);
            }
            else
            {
                ctx.Response.ContentType = "text/html";
                await ctx.Response.WriteAsync("<html><title>Fixture</title><body><video src='/clip.mp4' controls></video></body></html>");
            }
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await site.StartAsync(timeout.Token);
        var item = Video.FromLink(site.Urls.Single() + "/watch");
        await using var player = await Playback.StartAsync(tv, tv.Device, item, PlaybackMode.Direct, progress, timeout.Token);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        Assert.Equal(await File.ReadAllBytesAsync(file), await http.GetByteArrayAsync(player.Source.Url));
    }

    private sealed class MediaToolFactAttribute : FactAttribute
    {
        public MediaToolFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VESPER_TEST_CLIP")))
                Skip = "Requires ffmpeg, ffprobe, yt-dlp and VESPER_TEST_CLIP pointing to a short MP4.";
        }
    }

    public void Dispose() => folder.Delete(true);
}
