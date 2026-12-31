using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SidMixMe.Audio;

internal static class ResamplerChecks511
{
    internal static void Run(Action<string, bool> check)
    {
        short[] track = new short[4096];
        new Random(511).NextBytes(MemoryMarshal.AsBytes(track.AsSpan()));
        const int longest = 476; // stretch candidate search
        float[] actual = new float[longest], expected = new float[longest];
        foreach (double step in new[] { 1, 4, 1.0002, 0.9998, 1.4 })
        {
            bool equal = true;
            foreach (int count in new[] { 7, 8, 63, 64, 256, longest })
            foreach (double start in new[] { -30, 23, 40.625, 42.3125 + 1.0 / 512, Math.BitDecrement(128.0),
                1950.00012345, 2050.99999, track.Length - 80.25 })
            {
                Interpolator.Read(track, start, step, actual.AsSpan(0, count));
                // Single-sample calls always use the general kernel. Include
                // signed zeros when comparing the SIMD path and scalar edges.
                for (int i = 0; i < count; ++i)
                    Interpolator.Read(track, start + i * step, step, expected.AsSpan(i, 1));
                equal &= MemoryMarshal.AsBytes(actual.AsSpan(0, count))
                    .SequenceEqual(MemoryMarshal.AsBytes(expected.AsSpan(0, count)));
            }
            check($"resampling at stride {step} matches individual samples bit for bit at grain boundaries", equal);
            equal = true;
            foreach (double start in new[] { 0, 64.221, 110.03125, 4090.5 })
            {
                Interpolator.Read(track, start, step, actual.AsSpan(0, 16));
                for (int i = 0; i < 16; ++i)
                    equal &= BitConverter.SingleToInt32Bits(actual[i]) ==
                        BitConverter.SingleToInt32Bits(Reference(track, start + i * step, step));
            }
            check($"SIMD stride {step} retains the scalar Kaiser-sinc weights and accumulation", equal);
        }
    }

    // Independent scalar reference, including the original window calculation.
    // Only the final reduction of the eight totals follows the runtime's order.
    private static float Reference(short[] track, double at, double step)
    {
        int first = (int)Math.Floor(at) - 23;
        double place = (at - Math.Floor(at)) * 256;
        int phase = Math.Min((int)place, 255);
        float fraction = (float)(place - phase);
        double cutoff = step <= 1.002 ? 1 : Math.Max(32, (int)(64 / step)) / 64d;
        Span<float> a = stackalloc float[48], b = stackalloc float[48], sums = stackalloc float[8];
        MakeRow(phase, cutoff, a);
        MakeRow(phase + 1, cutoff, b);
        sums.Clear();
        bool edge = first < 0 || first + 48 > track.Length;
        for (int i = 0; i < 48; ++i)
            if ((uint)(first + i) < (uint)track.Length)
                sums[edge ? 0 : i % 8] += track[first + i] * (a[i] + (b[i] - a[i]) * fraction);
        return edge ? sums[0] : Vector256.Sum(Vector256.LoadUnsafe(ref sums[0]));
    }

    private static void MakeRow(int phase, double cutoff, Span<float> row)
    {
        double total = 0;
        for (int i = 0; i < 48; ++i)
        {
            double x = i - 23 - phase / 256d, r = x / 24;
            double b = 8 * Math.Sqrt(1 - r * r);
            double window = 1, term = 1;
            for (int k = 1; k < 30; k++)
                window += term *= b / 2 / k * (b / 2 / k);
            double angle = Math.PI * x * cutoff;
            double weight = (x == 0 ? 1 : Math.Sin(angle) / angle) * (Math.Abs(r) >= 1 ? 0 : window);
            row[i] = (float)weight;
            total += weight;
        }
        for (int i = 0; i < row.Length; ++i) row[i] /= (float)(total * 32768);
    }
}
