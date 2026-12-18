using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Vesper.Player;
using App = Vesper.Player.DisplayAudioSelection.App;

namespace Vesper.Tests;

public sealed class DisplayAudioTests
{
    private static ApplicationWindow Window(uint pid, int monitor = 2, bool minimized = false) =>
        new(1, pid, monitor, minimized);

    private static readonly Dictionary<uint, App> Processes = new()
    {
        [0] = new(0, "system"),
        [1] = new(0, "explorer.exe"),
        [2] = new(1, "ShellExperienceHost.exe"),
        [3] = new(1, "firefox.exe"),
        [4] = new(3, "helper.exe"),
        [5] = new(1, "player.exe"),
        [6] = new(1, "firefox.exe")
    };

    private static DisplayAudioSelection Selection(params ApplicationWindow[] windows) =>
        DisplayAudioSelection.Select(2, windows, Processes);

    [Fact]
    public void EmptyScreenShellToastsAndOtherMonitorsAreSilent()
    {
        var result = Selection(Window(0), Window(1), Window(2), Window(3, monitor: 1), Window(4, monitor: 0),
            Window(5, minimized: true), Window(99));
        Assert.Empty(result.Roots);
        Assert.Equal(DisplayAudioState.Waiting, result.State);
    }

    [Fact]
    public void OneSourcePerAppTreeEvenWithMultipleWindows()
    {
        var result = Selection(Window(3), Window(3), Window(4), Window(5));
        Assert.Equal([3u, 5u], result.Roots.Order());
        Assert.Equal(DisplayAudioState.Active, result.State);
    }

    [Fact]
    public void FirefoxOnTwoDisplaysIsSkippedButADedicatedInstanceCanPlay()
    {
        var blocked = Selection(Window(3), Window(3, monitor: 1));
        Assert.Empty(blocked.Roots);
        Assert.Equal(DisplayAudioState.SharedFirefox, blocked.State);

        var separate = Selection(Window(3), Window(3, monitor: 1), Window(6));
        Assert.Equal([6u], separate.Roots);
        Assert.Equal(DisplayAudioState.PartialFirefox, separate.State);
    }

    [Fact]
    public void AChildElsewhereAlsoDisqualifiesItsParent()
    {
        var blocked = Selection(Window(3), Window(4, monitor: 1));
        Assert.Empty(blocked.Roots);
        Assert.True(blocked.SharedAppSkipped);
        Assert.Equal(DisplayAudioState.SharedApp, Selection(Window(5), Window(5, 1, minimized: true)).State);
    }

    [Fact]
    public async Task ScreenFollowsAppsWithoutReopeningUnchangedStreams()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var control = new LiveAudio(false);
        var started = new ConcurrentQueue<uint>();
        var retired = new ConcurrentQueue<uint>();
        var selection = Selection(Window(3));
        using var sink = new Samples();
        async Task Source(uint pid, CaptureAudio.WritePcm write, CancellationToken token)
        {
            started.Enqueue(pid);
            var packet = new byte[480 * 4 * 3];
            MemoryMarshal.Cast<byte, short>(packet.AsSpan()).Fill((short)(pid * 5000));
            try
            {
                while (true)
                {
                    await write(packet, token);
                    await Task.Delay(20, token);
                }
            }
            finally { retired.Enqueue(pid); }
        }

        var pump = CaptureAudio.PumpDisplayAsync(control, sink, () => Volatile.Read(ref selection),
            Source, new CaptureVolume(), stop.Token);
        try
        {
            await sink.Expect(0, stop.Token);
            Assert.Empty(started);
            control.Enabled = true;
            await sink.Expect(15_000, stop.Token);
            Volatile.Write(ref selection, Selection(Window(3), Window(5)));
            await sink.Expect(29_204, stop.Token); // combined peak limited to -1 dBFS
            Volatile.Write(ref selection, Selection(Window(3, monitor: 1), Window(5)));
            await sink.Expect(25_000, stop.Token);
            while (retired.IsEmpty) await Task.Delay(10, stop.Token);
            Assert.Equal([3u], retired);
            Volatile.Write(ref selection, Selection());
            await sink.Expect(0, stop.Token);
            Assert.Equal([3u, 5u], started);
            Assert.False(control.Failed);
            Assert.False(pump.IsCompleted);
        }
        finally { stop.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump);
        Assert.Equal([3u, 5u], retired);
    }

    [Fact]
    public void MixedAudioLimitsBothChannelsBeforeConvertingToSixteenBits()
    {
        short[] output = new short[4];
        new CaptureAudio.Limiter().ApplyMix([60_000, -30_000, 30_000, -15_000], output, 0);
        Assert.Equal([29_204, -14_602, 14_602, -7_301], output);
    }

    [Fact]
    public async Task LosingOneAppKeepsTheOthersPlaying()
    {
        var control = new LiveAudio(true);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var sink = new Samples();
        async Task Source(uint pid, CaptureAudio.WritePcm write, CancellationToken token)
        {
            if (pid == 3) throw new IOException("App closed.");
            var packet = new byte[480 * 4];
            MemoryMarshal.Cast<byte, short>(packet.AsSpan()).Fill(500);
            while (true)
            {
                await write(packet, token);
                await Task.Delay(10, token);
            }
        }

        var pump = CaptureAudio.PumpDisplayAsync(control, sink, () => Selection(Window(3), Window(5)),
            Source, new CaptureVolume(), stop.Token);
        try
        {
            await sink.Expect(500, stop.Token);
            Assert.True(control.Enabled);
            Assert.False(pump.IsCompleted);
        }
        finally { stop.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump);
    }

    [Fact]
    public async Task InvalidPidCannotFallBackToComputerAudio()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var sink = new Samples();
        var control = new LiveAudio(true);
        var calls = 0;
        var pump = CaptureAudio.PumpDisplayAsync(control, sink, () => new([0], false),
            (_, _, _) => { calls++; return Task.CompletedTask; }, new CaptureVolume(), stop.Token);
        try
        {
            while (!control.Failed) await Task.Delay(10, stop.Token);
            await sink.Expect(0, stop.Token);
            Assert.False(control.Enabled);
            Assert.Equal(0, calls);
        }
        finally { stop.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump);
    }

    private sealed class Samples : MemoryStream
    {
        private readonly Channel<short> values = Channel.CreateUnbounded<short>();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken ct = default)
        {
            Assert.Equal(480 * 4, packet.Length);
            var samples = MemoryMarshal.Cast<byte, short>(packet.Span);
            values.Writer.TryWrite(samples[0]);
            return ValueTask.CompletedTask;
        }

        internal async Task Expect(short value, CancellationToken ct)
        {
            while (await values.Reader.ReadAsync(ct) != value) { }
        }
    }
}
