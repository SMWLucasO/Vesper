using System.Runtime.InteropServices;
using Vesper.Player;

namespace Vesper.Tests;

public sealed class CaptureVolumeTests
{
    [Fact]
    public void VolumeIsBoundedAndBelongsToOneSelection()
    {
        var target = new CaptureTarget(CaptureKind.Window, 12, 144, "Synthetic", false);
        Assert.Equal(0, target.Volume.BoostDb);
        target.Volume.BoostDb = int.MaxValue;
        Assert.Equal(24, target.Volume.BoostDb);
        var another = new CaptureTarget(CaptureKind.Window, 12, 144, "Synthetic", false);
        Assert.Equal(0, another.Volume.BoostDb);
        target.Volume.BoostDb = int.MinValue;
        Assert.Equal(0, target.Volume.BoostDb);
    }

    [Fact]
    public void RecordCopiesApplyLiveChangesToTheNextPacket()
    {
        var target = new CaptureTarget(CaptureKind.Window, 12, 144, "Synthetic", false);
        var video = Video.FromCapture(target with { IncludeAudio = true });
        Assert.Same(target.Volume, video.Capture!.Volume);
        using var output = new MemoryStream();
        var pcm = new CaptureAudio.PcmOutput(output, 480, default, video.Capture.Volume);
        short[] frame = [1000, -500];
        var pin = GCHandle.Alloc(frame, GCHandleType.Pinned);
        try
        {
            foreach (int db in new[] { 0, 6, 24, 0 })
            {
                pcm.CopyPacket(pin.AddrOfPinnedObject(), 1, false);
                target.Volume.BoostDb = db;
                pcm.WritePacket(1);
            }
            target.Volume.BoostDb = 24;
            pcm.CopyPacket(0, 1, true);
            pcm.WritePacket(1);
        }
        finally { pin.Free(); }

        short[] expected = [1000, -500, 1995, -998, 15849, -7924, 1000, -500, 0, 0];
        Assert.Equal(expected, MemoryMarshal.Cast<byte, short>(output.ToArray()).ToArray());
    }

    [Fact]
    public void UnityLeavesEveryPossiblePcmValueUntouchedAndClearsPreviousLimiting()
    {
        var limiter = new CaptureAudio.Limiter();
        limiter.Apply([short.MinValue, short.MaxValue], 24);
        var fullRange = new short[65536];
        for (int i = 0; i < fullRange.Length; i++) fullRange[i] = (short)(short.MinValue + i);
        var copy = fullRange.ToArray();
        limiter.Apply(copy, 0);
        Assert.Equal(fullRange, copy);
        short[] quiet = [100, -100];
        limiter.Apply(quiet, 20);
        Assert.Equal(new short[] { 1000, -1000 }, quiet);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(12)]
    [InlineData(24)]
    public void QuietStereoSignalReceivesTheRequestedAmplitudeGain(int db)
    {
        short[] wave = new short[2 * 480];
        for (int i = 0; i < wave.Length / 2; i++)
        {
            wave[i * 2] = (short)(900 * Math.Sin(i * Math.PI / 24));
            wave[i * 2 + 1] = (short)(500 * Math.Cos(i * Math.PI / 12));
        }
        var boosted = wave.ToArray();
        new CaptureAudio.Limiter().Apply(boosted, db);
        for (int i = 0; i < wave.Length; i++)
            Assert.InRange(Math.Abs(boosted[i] - wave[i] * Math.Pow(10, db / 20d)), 0, 0.50001);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EitherChannelLimitsBothWithoutClippingOrFlatteningTheWave(bool swap)
    {
        short[] packet = [short.MinValue, 16384, -16384, 8192, 0, 0, 16384, -8192, short.MaxValue, -16384];
        if (swap)
            for (int i = 0; i < packet.Length; i += 2)
                (packet[i], packet[i + 1]) = (packet[i + 1], packet[i]);
        var result = packet.ToArray();
        new CaptureAudio.Limiter().Apply(result, 24);
        Assert.InRange(Math.Abs((int)result[swap ? 1 : 0]), 29000, 29300);
        double scale = result[swap ? 1 : 0] / (double)short.MinValue;
        for (int i = 0; i < packet.Length; i++)
            Assert.InRange(Math.Abs(result[i] - packet[i] * scale), 0, 1);
    }

    [Fact]
    public void GainRecoversSmoothlyAcrossPacketBoundariesAndDuringSilence()
    {
        var limiter = new CaptureAudio.Limiter();
        limiter.Apply([short.MinValue, 0], 24);
        var quiet = new short[2 * 480];
        int previous = 891;
        for (int packet = 0; packet < 100; packet++)
        {
            quiet.AsSpan().Fill(1000);
            limiter.Apply(quiet, 24);
            for (int i = 0; i < quiet.Length; i += 2)
            {
                Assert.InRange(quiet[i] - previous, 0, 2);
                Assert.Equal(quiet[i], quiet[i + 1]);
                previous = quiet[i];
            }
        }
        Assert.Equal(15849, previous);

        limiter.Apply([0, short.MaxValue], 24);
        var silence = new short[2 * 48000];
        limiter.Apply(silence, 24);
        Assert.False(silence.AsSpan().ContainsAnyExcept((short)0));
        short[] next = [-1000, 1000];
        limiter.Apply(next, 24);
        Assert.Equal(new short[] { -15849, 15849 }, next);
    }

    [Fact]
    public void SteadyStateProcessingUsesTheOriginalBufferWithoutAllocating()
    {
        var limiter = new CaptureAudio.Limiter();
        Span<short> samples = stackalloc short[960];
        samples.Fill(1000);
        limiter.Apply(samples, 24);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            samples.Fill(1000);
            samples[^1] = short.MinValue;
            limiter.Apply(samples, 24);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
    }
}
