namespace Vesper.Player;

internal static partial class CaptureAudio
{
    // One instance per PCM stream. Both channels receive the same gain, even
    // when a transient occurs on just one side of the stereo image.
    internal sealed class Limiter
    {
        private const double Ceiling = 29_204; // -1 dBFS leaves headroom before AAC encoding.
        private const int BlockSamples = 2 * FramesPerSecond / 100;
        private static readonly double ReleasePerFrame = Math.Pow(10, 36d / (20 * FramesPerSecond));
        private double _limit = double.PositiveInfinity;

        public void Apply(Span<short> stereo, int boostDb)
        {
            if (boostDb == 0)
            {
                _limit = double.PositiveInfinity;
                return;
            }

            double requested = Math.Pow(10, boostDb / 20d);
            while (!stereo.IsEmpty)
            {
                // Inspect only samples already in the current packet, at most
                // 10 ms at once. A peak is protected from its very first frame.
                var block = stereo[..Math.Min(stereo.Length, BlockSamples)];
                stereo = stereo[block.Length..];
                int peak = 0;
                foreach (short sample in block)
                    peak = Math.Max(peak, Math.Abs((int)sample));

                double allowed = peak * requested > Ceiling ? Ceiling / peak : requested;
                double gain = Math.Min(_limit, allowed);
                for (int i = 0; i < block.Length; i += 2)
                {
                    block[i] = (short)Math.Round(block[i] * gain);
                    block[i + 1] = (short)Math.Round(block[i + 1] * gain);
                    // Release by 36 dB per second without jumping at packet boundaries.
                    if (gain < allowed) gain = Math.Min(allowed, gain * ReleasePerFrame);
                }
                _limit = gain < requested ? gain : double.PositiveInfinity;
            }
        }
    }
}
