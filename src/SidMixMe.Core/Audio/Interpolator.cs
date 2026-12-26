using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SidMixMe.Audio;

/// <summary>
/// Reads a track between its samples: 48 taps of a windowed sinc, level to 19.5 kHz. Read
/// faster than it was made, a track loses what would otherwise come back as false tones.
/// </summary>
internal static class Interpolator
{
    private const int Taps = 48, Phases = 256;
    private const int Cutoffs = 64, LowestCutoff = Cutoffs / 2;
    private const double Beta = 8;   // Kaiser's window, 80 dB
    private static readonly float[]?[] Tables = new float[Cutoffs + 1][];

    // The first is needed always; the others by the first tune that runs as on a turntable.
    static Interpolator() => Tables[Cutoffs] = Build(1);

    private static float[] Build(double cutoff)
    {
        var table = new float[(Phases + 1) * Taps];
        for (int phase = 0; phase <= Phases; phase++)
        {
            double sum = 0;
            for (int tap = 0; tap < Taps; tap++)
            {
                double x = tap - (Taps / 2 - 1) - (double)phase / Phases, r = x / (Taps / 2);
                double window = Math.Abs(r) >= 1 ? 0 : Bessel(Beta * Math.Sqrt(1 - r * r));
                double value = (Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * x * cutoff) / (Math.PI * x * cutoff)) * window;
                table[phase * Taps + tap] = (float)value;
                sum += value;
            }
            for (int tap = 0; tap < Taps; tap++)
                table[phase * Taps + tap] /= (float)(sum * 32768);
        }
        return table;
    }

    private static double Bessel(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; k < 30; k++)
            sum += term *= x / 2 / k * (x / 2 / k);
        return sum;
    }

    /// <summary>Fills target from position on, step samples apart. Outside the track is silence.</summary>
    // Optimised at once: the first seconds of playing must not run on unoptimised code.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Read(ReadOnlySpan<short> track, double position, double step, Span<float> target)
    {
        // A hair above 1 is the resampler's rounding, not a tempo.
        int cutoff = step <= 1.002 ? Cutoffs : Math.Max(LowestCutoff, (int)(Cutoffs / step));
        ref float table = ref MemoryMarshal.GetArrayDataReference(Tables[cutoff] ??= Build((double)cutoff / Cutoffs));
        ref short samples = ref MemoryMarshal.GetReference(track);
        for (int i = 0; i < target.Length; i++)
        {
            double at = position + i * step;
            double whole = Math.Floor(at), place = (at - whole) * Phases;
            long first = (long)whole - (Taps / 2 - 1);
            int phase = Math.Min((int)place, Phases - 1);
            float part = (float)(place - phase);
            ref float a = ref Unsafe.Add(ref table, phase * Taps), b = ref Unsafe.Add(ref a, Taps);
            if (first >= 0 && first + Taps <= track.Length)
            {
                Vector256<float> sum = Vector256<float>.Zero, share = Vector256.Create(part);
                for (int tap = 0; tap < Taps; tap += 16)
                {
                    (Vector256<int> low, Vector256<int> high) = Vector256.Widen(Vector256.LoadUnsafe(ref samples, (nuint)(first + tap)));
                    Vector256<float> a0 = Vector256.LoadUnsafe(ref a, (nuint)tap), a1 = Vector256.LoadUnsafe(ref a, (nuint)tap + 8);
                    sum += Vector256.ConvertToSingle(low) * (a0 + (Vector256.LoadUnsafe(ref b, (nuint)tap) - a0) * share);
                    sum += Vector256.ConvertToSingle(high) * (a1 + (Vector256.LoadUnsafe(ref b, (nuint)tap + 8) - a1) * share);
                }
                target[i] = Vector256.Sum(sum);
            }
            else
            {
                float sum = 0;
                for (int tap = 0; tap < Taps; tap++)
                {
                    long index = first + tap;
                    if (index >= 0 && index < track.Length)
                        sum += track[(int)index] * (Unsafe.Add(ref a, tap) + (Unsafe.Add(ref b, tap) - Unsafe.Add(ref a, tap)) * part);
                }
                target[i] = sum;
            }
        }
    }
}
