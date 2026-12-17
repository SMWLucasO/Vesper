using System.Runtime.InteropServices;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class CaptureAudioTests
{
    [Fact]
    public void OnlyZeroPidRequestsAudioOutsideTheSelectedProcessTree()
    {
        Assert.Equal(12, Marshal.SizeOf<CaptureAudio.Activation>());
        Assert.Equal([1u, 42u, 0u], ActivationWords(42));
        Assert.Equal([1u, (uint)Environment.ProcessId, 0u], ActivationWords((uint)Environment.ProcessId));
        Assert.Equal([1u, (uint)Environment.ProcessId, 1u], ActivationWords(0));
    }

    private static uint[] ActivationWords(uint pid)
    {
        var activation = new CaptureAudio.Activation(pid);
        return MemoryMarshal.Cast<CaptureAudio.Activation, uint>(new ReadOnlySpan<CaptureAudio.Activation>(in activation)).ToArray();
    }

    [Fact]
    public void FormatIsStereoSignedLittleEndianPcm()
    {
        var format = new CaptureAudio.WaveFormat();
        Assert.Equal(18, Marshal.SizeOf<CaptureAudio.WaveFormat>());
        Assert.Equal(1, format.FormatTag);
        Assert.Equal(2, format.Channels);
        Assert.Equal(48000u, format.SampleRate);
        Assert.Equal(192000u, format.BytesPerSecond);
        Assert.Equal(4, format.BlockAlign);
        Assert.Equal(16, format.BitsPerSample);
        Assert.Equal(0, format.ExtraSize);
    }

    [Fact]
    public void PacketsAreHeaderlessAndSilentFlagsClearPreviousSamples()
    {
        using var output = new MemoryStream();
        var pcm = new CaptureAudio.PcmOutput(output, 480, default);
        byte[] source = [0x00, 0x80, 0xFF, 0x7F, 0x02, 0x01, 0x04, 0x03];
        var pin = GCHandle.Alloc(source, GCHandleType.Pinned);
        try { pcm.CopyPacket(pin.AddrOfPinnedObject(), 2, false); }
        finally { pin.Free(); }
        pcm.WritePacket(2);
        pcm.CopyPacket(0, 2, true);
        pcm.WritePacket(2);
        Assert.Equal(source.Concat(new byte[source.Length]), output.ToArray());
        Assert.Throws<InvalidOperationException>(() => pcm.CopyPacket(0, 1, false));
        Assert.Throws<InvalidOperationException>(() => pcm.CopyPacket(0, 481, true));
    }

    [Fact]
    public void SilenceFollowsElapsedTimeWithoutDuplicatingValidFramesOrReplayingLongGaps()
    {
        using var output = new MemoryStream();
        var pcm = new CaptureAudio.PcmOutput(output, 480, default);
        pcm.CopyPacket(0, 480, true);
        pcm.WritePacket(480);
        pcm.FillSilence(TimeSpan.FromMilliseconds(30));
        Assert.Equal(1920, output.Length);
        for (int i = 30; i <= 1020; i++)
            pcm.FillSilence(TimeSpan.FromMilliseconds(i));
        Assert.Equal(192000, output.Length);
        pcm.FillSilence(TimeSpan.FromHours(4));
        Assert.Equal(192000 + 19200, output.Length);
        Assert.True(output.GetBuffer().AsSpan(0, (int)output.Length).IndexOfAnyExcept((byte)0) < 0);
    }

    [Fact]
    public void BrokenPipeIsReportedToTheEncoder()
    {
        using var pipe = new BlockedStream();
        var pcm = new CaptureAudio.PcmOutput(pipe, 480, default);
        var failure = new IOException("Broken pipe.");
        pipe.Release.SetException(failure);
        Assert.Same(failure, Assert.Throws<IOException>(() => pcm.FillSilence(TimeSpan.FromSeconds(1))));
    }

    [Fact]
    public async Task CancellationInterruptsBlockedOutputWithoutOwningIt()
    {
        using var pipe = new BlockedStream();
        using var stop = new CancellationTokenSource();
        var pcm = new CaptureAudio.PcmOutput(pipe, 480, stop.Token);
        var write = Task.Run(() => pcm.FillSilence(TimeSpan.FromSeconds(1)));
        try
        {
            await pipe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(pipe.CanWrite);
        }
        finally { pipe.Release.TrySetResult(); }
    }

    private sealed class BlockedStream : MemoryStream
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            return new ValueTask(Release.Task);
        }
    }

    [Fact]
    public async Task AlreadyCancelledDoesNotStartActivation()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CaptureAudio.PumpAsync((uint)Environment.ProcessId, Stream.Null, new CancellationToken(true)));
    }

    private sealed class SelfLoopbackFactAttribute : FactAttribute
    {
        public SelfLoopbackFactAttribute()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)
                || Environment.GetEnvironmentVariable("VESPER_SELF_LOOPBACK_TEST") != "1")
                Skip = "Opt in on Windows 11 to test only the silent test host process.";
        }
    }

    [SelfLoopbackFact]
    public async Task SilentTestProcessStartsAndStops()
    {
        uint self = (uint)Environment.ProcessId;
        Assert.NotEqual(0u, self);
        Assert.Equal([1u, self, 0u], ActivationWords(self));
        using var output = new MemoryStream();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var pump = CaptureAudio.PumpAsync(self, output, stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump.WaitAsync(TimeSpan.FromSeconds(6)));
        Assert.InRange(output.Length, 192000, 4 * 192000);
        Assert.Equal(0, output.Length % 4);
        // Windows' conversion to 16-bit PCM may dither digital silence.
        // Even the loudest sample should remain below -80 dBFS.
        int peak = 0;
        var samples = MemoryMarshal.Cast<byte, short>(output.GetBuffer().AsSpan(0, (int)output.Length));
        foreach (short sample in samples) peak = Math.Max(peak, Math.Abs((int)sample));
        Assert.InRange(peak, 0, 3);
    }
}
