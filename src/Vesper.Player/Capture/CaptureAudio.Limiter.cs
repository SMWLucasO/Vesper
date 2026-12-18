using System.Numerics;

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

            Apply<short>(stereo, stereo, boostDb);
        }

        // Sum into 32-bit samples first. Limit before narrowing so simultaneous
        // players cannot clip or wrap around, even with no extra boost.
        public void ApplyMix(ReadOnlySpan<int> sum, Span<short> output, int boostDb) =>
            Apply(sum, output, boostDb);

        private void Apply<T>(ReadOnlySpan<T> input, Span<short> output, int boostDb) where T : IBinaryInteger<T>
        {
            double requested = Math.Pow(10, boostDb / 20d);
            while (!input.IsEmpty)
            {
                var block = input[..Math.Min(input.Length, BlockSamples)];
                input = input[block.Length..];
                int peak = 0;
                foreach (T sample in block)
                    peak = Math.Max(peak, Math.Abs(int.CreateChecked(sample)));

                double allowed = peak * requested > Ceiling ? Ceiling / peak : requested;
                double gain = Math.Min(_limit, allowed);
                for (int i = 0; i < block.Length; i += 2)
                {
                    output[i] = (short)Math.Round(int.CreateChecked(block[i]) * gain);
                    output[i + 1] = (short)Math.Round(int.CreateChecked(block[i + 1]) * gain);
                    // Release by 36 dB per second without jumping at packet boundaries.
                    if (gain < allowed) gain = Math.Min(allowed, gain * ReleasePerFrame);
                }
                output = output[block.Length..];
                _limit = gain < requested ? gain : double.PositiveInfinity;
            }
        }
    }
}
