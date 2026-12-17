using Vesper.Core;

namespace Vesper.Player;

/// <summary>Detect a stalled playhead only from repeated positive TV reports.</summary>
public sealed class PlaybackClock
{
    private TimeSpan? previous;
    private TimeSpan since;
    private int repeats;
    public TimeSpan Stationary { get; private set; }

    public bool Observe(PlaybackStatus status, TimeSpan elapsed)
    {
        var current = status.State == PlaybackState.Playing && status.Position > TimeSpan.Zero
            ? status.Position : null;
        if (!current.HasValue || current != previous || elapsed < since)
        {
            previous = current;
            since = elapsed;
            repeats = 0;
            Stationary = TimeSpan.Zero;
            return false;
        }
        Stationary = elapsed - since;
        return ++repeats >= 2 && Stationary >= TimeSpan.FromSeconds(5);
    }
}
