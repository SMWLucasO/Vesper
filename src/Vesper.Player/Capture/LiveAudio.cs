namespace Vesper.Player;

public enum DisplayAudioState { Waiting, Active, SharedApp, SharedFirefox, Partial, PartialFirefox, Ready, TvOutput, LocalOutput, Unavailable }

/// <summary>One sharing session. Each change invalidates all packets from the previous source.</summary>
public sealed class LiveAudio(bool enabled)
{
    internal sealed class Request(bool enabled, bool failed = false)
    {
        public bool Enabled { get; } = enabled;
        public bool Failed { get; } = failed;
        public volatile DisplayAudioState DisplayState;
    }
    private Request current = new(enabled);
    internal Request Current => Volatile.Read(ref current);

    public bool Enabled
    {
        get => Current.Enabled;
        set => Volatile.Write(ref current, new Request(value));
    }

    public bool Failed => Current.Failed;
    public DisplayAudioState DisplayState => Current.DisplayState;

    internal void Fail(Request request) =>
        Interlocked.CompareExchange(ref current, new Request(false, failed: true), request);
}
