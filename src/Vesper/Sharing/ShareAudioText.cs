using Vesper.Player;

namespace Vesper;

internal sealed record ShareAudioText(string Before, string During, string Description)
{
    internal static readonly ShareAudioText Screen = new("Include screen audio", "Share screen audio",
        "Only apps on the extended screen");
    internal static readonly ShareAudioText Computer = new("Include PC audio", "Share PC audio",
        "All PC sound, including notifications");
    internal static readonly ShareAudioText Application = new("Include app audio", "Share app audio",
        "Sound from all windows of this app");

    internal static ShareAudioText For(CaptureAudioScope scope) => scope switch
    {
        CaptureAudioScope.Computer => Computer,
        CaptureAudioScope.Application => Application,
        CaptureAudioScope.ExtendedDisplay => Screen,
        _ => throw new ArgumentOutOfRangeException(nameof(scope))
    };

    internal const string ScreenHelp = "Only apps on this screen. Apps with windows on other screens are skipped. " +
        "With VB-CABLE, sound follows the app to the TV and back while enabled. If a player stays local, choose CABLE Input in that app.";

    internal static string? Hint(DisplayAudioState state) => state switch
    {
        DisplayAudioState.Active => "Audio on · also plays on PC",
        DisplayAudioState.Waiting => "Move an app to the TV for audio",
        DisplayAudioState.SharedFirefox => "Firefox muted · also open on PC",
        DisplayAudioState.SharedApp => "Shared app skipped · use a separate player",
        DisplayAudioState.PartialFirefox => "Screen audio on · shared Firefox skipped",
        DisplayAudioState.Partial => "Screen audio on · shared apps skipped",
        DisplayAudioState.Ready => "TV audio ready · start playback",
        DisplayAudioState.TvOutput => "TV audio isolated · VB-CABLE",
        DisplayAudioState.LocalOutput => "PC audio skipped · use CABLE Input",
        DisplayAudioState.Unavailable => "App audio unavailable · toggle to retry",
        _ => null
    };
}
