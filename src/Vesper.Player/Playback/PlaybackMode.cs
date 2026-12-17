using Vesper.Core;

namespace Vesper.Player;

public enum PlaybackMode { Direct, Compatible, LowBandwidth, Compact, Adaptive4K }

/// <summary>Capabilities shared by the picker and playback startup.</summary>
public static class PlaybackModeExtensions
{
    // A null video means the user is choosing a mode before opening a file.
    public static bool SupportsSource(this PlaybackMode mode, Video? video) => mode switch
    {
        PlaybackMode.Direct => true,
        PlaybackMode.Adaptive4K => video is null or { FilePath: not null } or { IsYouTubePage: true },
        PlaybackMode.Compatible or PlaybackMode.Compact or PlaybackMode.LowBandwidth => video is null or { FilePath: not null },
        _ => false
    };

    public static bool SupportsReceiver(this PlaybackMode mode, ReceiverKind kind) =>
        mode != PlaybackMode.Adaptive4K || kind == ReceiverKind.Dlna;

    public static bool IsProgressive(this PlaybackMode mode) =>
        mode is PlaybackMode.LowBandwidth or PlaybackMode.Adaptive4K;
}
