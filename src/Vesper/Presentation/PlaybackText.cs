using Vesper.Player;

namespace Vesper;

/// <summary>Formats stream metadata using the desktop user's culture.</summary>
internal static class PlaybackText
{
    public static string Time(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";

    public static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.##} GB",
        >= 1_000_000 => $"{bytes / 1e6:0.#} MB",
        >= 1000 => $"{bytes / 1000d:0.#} KB",
        _ => $"{bytes} B"
    };

    public static string Describe(Video video, VideoInfo? info, PlaybackMode mode)
    {
        if (video.Link != null && info == null)
        {
            return video.IsYouTubePage && mode == PlaybackMode.Adaptive4K ? "YouTube   ·   Compressed HEVC   ·   Up to 4K" :
                video.IsYouTubePage ? "YouTube   ·   Highest available quality" :
                video.IsPage ? "Video page" : $"Direct link   ·   {video.Link.IdnHost}";
        }

        var source = video.IsYouTubePage ? "YouTube" : video.IsPage ? "Web video" : video.Extension[1..].ToUpperInvariant();
        var fields = new List<string> { source };
        if (info is { Height: > 0 }) fields.Add(info.Height + "p");
        if (info?.Duration is { } duration) fields.Add(Time(duration));
        if ((video.Size ?? info?.Size) is long size)
        {
            fields.Add(Size(size));
            if (info?.Duration is { TotalSeconds: > 0 } time)
                fields.Add($"{size * 8d / time.TotalSeconds / 1e6:0.#} Mbps");
        }
        return string.Join("   ·   ", fields);
    }
}
