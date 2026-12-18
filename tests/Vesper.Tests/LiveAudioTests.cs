using Vesper.Player;

namespace Vesper.Tests;

public sealed class LiveAudioTests
{
    private const int Block = 480 * 2 * sizeof(short);

    [Fact]
    public void StartingSilentKeepsTheSameEncoderInputWhenUnmuted()
    {
        var control = new LiveAudio(false);
        var target = new CaptureTarget(CaptureKind.Monitor, 25, 0, "Display", false) { LiveAudio = control };
        var silent = MediaTools.CaptureArguments(target, null, true);
        Assert.Contains("pipe:0", silent);
        control.Enabled = true;
        Assert.Equal(silent, MediaTools.CaptureArguments(target, null, true));
    }

    [Fact]
    public async Task MutingClosesTheClientAndDiscardsQueuedSamples()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var control = new LiveAudio(false);
        int captures = 0, stops = 0;
        async Task Source(CaptureAudio.WritePcm write, CancellationToken token)
        {
            byte pattern = (byte)++captures;
            try
            {
                await write(Enumerable.Repeat(pattern, Block * 8).ToArray(), token);
                await Task.Delay(Timeout.Infinite, token);
            }
            finally { stops++; }
        }

        using var sink = new TestOutput(index =>
        {
            if (index == 2 || index == 6) control.Enabled = true;
            if (index == 4) control.Enabled = false;
            if (index == 7) stop.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CaptureAudio.PumpLiveAsync(control, sink, Source, stop.Token));

        Assert.Equal(2, captures);
        Assert.Equal(captures, stops);
        Assert.Equal(7 * Block, sink.Length);
        Assert.Equal([0, 0, 1, 1, 0, 0, 2], sink.Values);
    }

    [Fact]
    public async Task MutingStopsLoopbackEvenIfTheEncoderPipeIsBlocked()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var control = new LiveAudio(true);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Source(CaptureAudio.WritePcm write, CancellationToken token)
        {
            try
            {
                var packet = new byte[Block];
                while (true)
                {
                    await write(packet, token);
                    await Task.Delay(10, token);
                }
            }
            finally { stopped.TrySetResult(); }
        }

        using var sink = new BlockedPipe();
        var pump = CaptureAudio.PumpLiveAsync(control, sink, Source, stop.Token);
        await sink.Writing.Task.WaitAsync(stop.Token);
        control.Enabled = false;
        try
        {
            await stopped.Task.WaitAsync(stop.Token);
            Assert.False(pump.IsCompleted);
        }
        finally { stop.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump);
    }

    private sealed class BlockedPipe : MemoryStream
    {
        internal TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken ct = default)
        {
            Writing.TrySetResult();
            return new(Task.Delay(Timeout.Infinite, ct));
        }
    }

    [Fact]
    public async Task UnavailableAudioFallsBackToSilenceAndRequiresExplicitRetry()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var control = new LiveAudio(true);
        int attempts = 0;
        Task Fail(CaptureAudio.WritePcm _, CancellationToken ct)
        {
            attempts++;
            return Task.FromException(new InvalidOperationException("Device unavailable"));
        }
        using var sink = new TestOutput(index => { if (index == 4) stop.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CaptureAudio.PumpLiveAsync(control, sink, Fail, stop.Token));
        Assert.True(control.Failed);
        Assert.False(control.Enabled);
        Assert.Equal(1, attempts);
        Assert.Equal([0, 0, 0, 0], sink.Values);
    }

    [Fact]
    public void OldFailureCannotMuteANewSession()
    {
        var control = new LiveAudio(true);
        var previous = control.Current;
        control.Enabled = false;
        control.Enabled = true;
        control.Fail(previous);
        Assert.True(control.Enabled);
        Assert.False(control.Failed);
    }

    private sealed class TestOutput(Action<int> written) : MemoryStream
    {
        internal List<int> Values { get; } = [];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken ct = default)
        {
            Assert.Equal(Block, packet.Length);
            Assert.True(packet.Span.IndexOfAnyExcept(packet.Span[0]) < 0);
            Write(packet.Span);
            Values.Add(packet.Span[0]);
            written(Values.Count);
            return ValueTask.CompletedTask;
        }
    }
}
