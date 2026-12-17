using System.IO;
using System.Net.Http;
using System.Xml;
using Vesper.Core;
using Vesper.Dlna;

namespace Vesper;

/// <summary>Owned by the UI thread. A control panel gets a fresh session on every open.</summary>
internal sealed class TvAudioController
{
    private readonly Setting<int> volume;
    private readonly Setting<bool> mute;
    private CancellationTokenSource? session;
    private bool open;

    internal TvAudioController() : this(TvAudio.GetVolumeAsync, TvAudio.GetMuteAsync,
        TvAudio.SetVolumeAsync, TvAudio.SetMuteAsync)
    { }

    internal TvAudioController(Func<Receiver, CancellationToken, Task<int>> getVolume,
        Func<Receiver, CancellationToken, Task<bool>> getMute,
        Func<Receiver, int, CancellationToken, Task> setVolume,
        Func<Receiver, bool, CancellationToken, Task> setMute)
    {
        volume = new(getVolume, setVolume, Notify);
        mute = new(getMute, setMute, Notify);
    }

    public event Action? Changed;
    public int? Volume => open ? volume.Value : null;
    public bool? Muted => open ? mute.Value : null;
    public bool Loading => open && volume.Loading;
    public bool Failed => open && volume.Failed;

    public void Open(Receiver receiver, CancellationToken lifetime)
    {
        Disconnect();
        if (lifetime.IsCancellationRequested) return;
        session = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        open = true;
        var ct = session.Token;
        volume.Connect(receiver, ct);
        mute.Connect(receiver, ct);
        Notify();
    }

    public void Close()
    {
        open = false;
        // Closing immediately after a drag must not strand the receiver at
        // an intermediate level. Finish only the user's outstanding edits.
        if (!volume.PendingChange && !mute.PendingChange) Disconnect();
    }

    public void Disconnect()
    {
        open = false;
        session?.Cancel();
        session?.Dispose();
        session = null;
        volume.Clear();
        mute.Clear();
    }

    public void SetVolume(int value)
    {
        if (open) volume.Change(Math.Clamp(value, 0, 100));
    }

    public void ToggleMute()
    {
        if (Muted is bool muted) mute.Change(!muted);
    }

    private void Notify()
    {
        if (open) Changed?.Invoke();
        else Close();
    }

    // Volume and mute are independent. Some TVs implement only one, or
    // take several seconds to respond to GetMute even while playing normally.
    private sealed class Setting<T>(Func<Receiver, CancellationToken, Task<T>> read,
        Func<Receiver, T, CancellationToken, Task> write, Action notify) where T : struct
    {
        private Receiver? receiver;
        private CancellationToken token;
        private bool writing;
        private T? requested;

        public T? Value { get; private set; }
        public bool Loading { get; private set; }
        public bool Failed { get; private set; }
        public bool PendingChange => writing && !Loading;

        public void Clear()
        {
            receiver = null;
            Value = requested = null;
            Loading = Failed = writing = false;
        }

        public void Connect(Receiver target, CancellationToken ct)
        {
            receiver = target;
            token = ct;
            Loading = true;
            _ = SyncAsync(target, ct);
        }

        public void Change(T next)
        {
            if (receiver == null || token.IsCancellationRequested || Value is not T current ||
                EqualityComparer<T>.Default.Equals(next, current)) return;
            Value = requested = next;
            if (!writing) _ = SyncAsync(receiver, token);
            notify();
        }

        private async Task SyncAsync(Receiver target, CancellationToken ct)
        {
            writing = true;
            try
            {
                do
                {
                    if (requested is T desired)
                    {
                        requested = null;
                        await write(target, desired, ct);
                        // Send the first click immediately. While the TV catches up,
                        // collapse further clicks into one absolute setting per burst.
                        await Task.Delay(180, ct);
                        if (requested.HasValue) continue;
                    }
                    var actual = await read(target, ct);
                    if (ct.IsCancellationRequested) return;
                    if (!requested.HasValue) Value = actual;
                }
                while (requested.HasValue);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                or XmlException or OperationCanceledException or TimeoutException or InvalidOperationException
                or NotSupportedException)
            {
                if (ct.IsCancellationRequested) return;
                // A failed setter can still have reached the receiver. Never
                // retry it or allow a later click to use a guessed starting level.
                Value = requested = null;
                Failed = true;
            }
            if (ct.IsCancellationRequested) return;
            Loading = writing = false;
            notify();
        }
    }
}
