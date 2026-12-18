using System.IO;
using System.Net;
using System.Windows.Threading;
using Vesper;
using Vesper.Core;

internal static class TvAudioChecks
{
    private static readonly Receiver Tv = new("Synthetic TV", IPAddress.Loopback,
        ReceiverKind.Dlna, new Uri("http://127.0.0.1/"));

    public static void Run()
    {
        // Use the same single-threaded continuations as the sound panel.
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var checks = dispatcher.InvokeAsync(CheckAsync).Task.Unwrap();
        checks.GetAwaiter().OnCompleted(() => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        checks.GetAwaiter().GetResult();
    }

    private static async Task CheckAsync()
    {
        var writes = new List<int>();
        var muteWrites = new List<bool>();
        var previousRead = new TaskCompletionSource<int>();
        var finalWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int level = 8;
        bool muted = false;
        int reads = 0;
        var control = new TvAudioController(
            (_, _) => ++reads == 1 ? previousRead.Task : Task.FromResult(level),
            (_, _) => Task.FromResult(muted),
            (_, value, _) =>
            {
                writes.Add(value);
                level = Math.Min(15, value);
                if (level == 7) finalWrite.TrySetResult();
                return Task.CompletedTask;
            },
            (_, value, _) => { muteWrites.Add(value); muted = value; return Task.CompletedTask; });

        control.Open(Tv, default);
        control.SetVolume(60);
        if (!control.Loading || control.Volume.HasValue || writes.Count != 0)
            throw new InvalidOperationException("Volume input must wait for a successful read.");
        control.Open(Tv with { Name = "Another TV" }, default);
        previousRead.SetResult(90);
        await Task.Yield();
        if (control.Volume != 8 || control.Muted != false || writes.Count != 0 || muteWrites.Count != 0)
            throw new InvalidOperationException("Opening the panel must ignore stale responses and send no changes.");

        var confirmed = new TaskCompletionSource();
        control.Changed += () => { if (control.Volume == 15) confirmed.TrySetResult(); };
        control.SetVolume(9);
        control.SetVolume(10);
        control.SetVolume(16);
        control.ToggleMute();
        if (control.Volume != 16 || control.Muted != true || writes is not [9] || muteWrites is not [true])
            throw new InvalidOperationException("Rapid changes should display immediately and queue the latest level.");
        await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        if (writes is not [9, 16] || level != control.Volume)
            throw new InvalidOperationException("Unexpected TV write or readback level.");
        control.SetVolume(12);
        control.SetVolume(7);
        control.Close();
        control.SetVolume(80);
        await finalWrite.Task.WaitAsync(TimeSpan.FromSeconds(3));
        if (writes is not [9, 16, 12, 7] || control.Volume.HasValue)
            throw new InvalidOperationException("Closing during a slider drag must preserve the last requested level.");

        // A fast reopen cannot throw away the trailing edge of a burst.
        var sent = new List<int>();
        var lastSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var burst = new TvAudioController((_, _) => Task.FromResult(10), (_, _) => Task.FromResult(false),
            (_, v, _) =>
            {
                sent.Add(v);
                if (v == 14) lastSent.TrySetResult();
                return Task.CompletedTask;
            }, (_, _, _) => Task.CompletedTask);
        burst.Open(Tv, default);
        burst.SetVolume(11);
        burst.SetVolume(14);
        burst.Close();
        burst.Open(Tv, default);
        await lastSent.Task.WaitAsync(TimeSpan.FromSeconds(2));
        if (sent is not [11, 14] || burst.Volume != 14)
            throw new InvalidOperationException("Reopening lost the pending volume request.");
        burst.Disconnect();

        int laggingReads = 0, setCount = 0;
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lagging = new TvAudioController((_, _) =>
        {
            if (++laggingReads < 3) return Task.FromResult(10);
            settled.TrySetResult();
            return Task.FromResult(11);
        }, (_, _) => Task.FromResult(false), (_, _, _) => { setCount++; return Task.CompletedTask; },
            (_, _, _) => Task.CompletedTask);
        lagging.Open(Tv, default);
        bool bounced = false;
        lagging.Changed += () => bounced |= lagging.Volume == 10;
        lagging.SetVolume(11);
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        if (lagging.Volume != 11 || bounced || setCount != 1)
            throw new InvalidOperationException("Stale volume feedback must not move the thumb or repeat a write.");
        lagging.Disconnect();

        int attempts = 0;
        var failure = new TvAudioController((_, _) => Task.FromResult(8),
            (_, _) => throw new InvalidDataException(), (_, _, _) => { attempts++; throw new TimeoutException(); },
            (_, _, _) => throw new InvalidOperationException());
        failure.Open(Tv, default);
        if (failure.Volume != 8 || failure.Failed || failure.Muted != null)
            throw new InvalidOperationException("Missing mute support must leave volume usable.");
        failure.SetVolume(9);
        failure.SetVolume(10);
        if (attempts != 1 || !failure.Failed || failure.Volume != null)
            throw new InvalidOperationException("A failed command must invalidate the level and never be retried.");
        failure.Close();
    }
}
