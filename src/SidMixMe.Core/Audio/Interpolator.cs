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
    // The symmetric window is independent of playback speed. Only the sinc
    // changes when a tempo ramp crosses one of the anti-aliasing cutoffs.
    private static readonly double[] Window = BuildWindow();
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
                int offset = (tap - (Taps / 2 - 1)) * Phases - phase;
                double x = (double)offset / Phases, window = Window[Math.Abs(offset)];
                double value = (Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * x * cutoff) / (Math.PI * x * cutoff)) * window;
                table[phase * Taps + tap] = (float)value;
                sum += value;
            }
            for (int tap = 0; tap < Taps; tap++)
                table[phase * Taps + tap] /= (float)(sum * 32768);
        }
        return table;
    }

    private static double[] BuildWindow()
    {
        const int radius = Taps / 2 * Phases;
        var window = new double[radius + 1];
        for (int i = 0; i < radius; i++)
        {
            double r = (double)i / radius;
            window[i] = Bessel(Beta * Math.Sqrt(1 - r * r));
        }
        return window;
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
        // A pitch-preserving stretch reads overlapping grains at unit stride
        // and searches for matching waves at stride four. Don't round the SID
        // clock to either one. Even an integer step can lose a fractional bit
        // crossing a power of two, so check that the final phase is exact.
        if (target.Length >= 8 && step is 1 or 4 && position >= Taps / 2 - 1)
        {
            double last = position + (target.Length - 1) * step;
            double whole = Math.Floor(position), fraction = position - whole;
            if (last < track.Length - Taps / 2 && last - Math.Floor(last) == fraction)
            {
                double place = fraction * Phases;
                int phase = (int)place;
                ReadFixed(ref samples, (nuint)whole - (Taps / 2 - 1), (nuint)step,
                    ref Unsafe.Add(ref table, phase * Taps), (float)(place - phase), target);
                return;
            }
        }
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
                for (nuint tap = 0; tap < Taps; tap += 16)
                    sum = Accumulate(sum, ref samples, (nuint)first + tap,
                        Weights(ref a, tap, share), Weights(ref a, tap + 8, share));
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Weights(ref float a, nuint tap, Vector256<float> share)
    {
        var baseWeight = Vector256.LoadUnsafe(ref a, tap);
        return baseWeight + (Vector256.LoadUnsafe(ref a, tap + Taps) - baseWeight) * share;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Accumulate(Vector256<float> sum, ref short samples, nuint at,
        Vector256<float> a, Vector256<float> b)
    {
        var (low, high) = Vector256.Widen(Vector256.LoadUnsafe(ref samples, at));
        sum += Vector256.ConvertToSingle(low) * a;
        return sum + Vector256.ConvertToSingle(high) * b;
    }

    // Reuse the same 48 weights for the entire block. Keep the six additions
    // and the final reduction in precisely the variable-phase order.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ReadFixed(ref short samples, nuint at, nuint stride, ref float a, float part, Span<float> target)
    {
        var share = Vector256.Create(part);
        var a0 = Weights(ref a, 0, share);
        var a1 = Weights(ref a, 8, share);
        var a2 = Weights(ref a, 16, share);
        var a3 = Weights(ref a, 24, share);
        var a4 = Weights(ref a, 32, share);
        var a5 = Weights(ref a, 40, share);
        for (int i = 0; i < target.Length; i++, at += stride)
        {
            var sum = Accumulate(Vector256<float>.Zero, ref samples, at, a0, a1);
            sum = Accumulate(sum, ref samples, at + 16, a2, a3);
            sum = Accumulate(sum, ref samples, at + 32, a4, a5);
            target[i] = Vector256.Sum(sum);
        }
    }
}
