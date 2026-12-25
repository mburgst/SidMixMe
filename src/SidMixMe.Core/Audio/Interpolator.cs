using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SidMixMe.Audio;

/// <summary>Reads a track between its samples: 16 taps of a windowed sinc.</summary>
internal static class Interpolator
{
    private const int Taps = 16, Phases = 1024;
    private static readonly float[] Table = Build();

    private static float[] Build()
    {
        var table = new float[(Phases + 1) * Taps];
        for (int phase = 0; phase <= Phases; phase++)
        {
            double sum = 0;
            for (int tap = 0; tap < Taps; tap++)
            {
                double x = tap - (Taps / 2 - 1) - (double)phase / Phases;
                double window = Math.Abs(x) >= Taps / 2 ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * x / (Taps / 2)) + 0.08 * Math.Cos(2 * Math.PI * x / (Taps / 2));
                double value = (Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x)) * window;
                table[phase * Taps + tap] = (float)value;
                sum += value;
            }
            for (int tap = 0; tap < Taps; tap++)
                table[phase * Taps + tap] /= (float)(sum * 32768);
        }
        return table;
    }

    /// <summary>Fills target from position on, step samples apart. Outside the track is silence.</summary>
    // Optimised at once: the first seconds of playing must not run on unoptimised code.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Read(ReadOnlySpan<short> track, double position, double step, Span<float> target)
    {
        ref float table = ref MemoryMarshal.GetArrayDataReference(Table);
        ref short samples = ref MemoryMarshal.GetReference(track);
        for (int i = 0; i < target.Length; i++)
        {
            double at = position + i * step;
            double whole = Math.Floor(at);
            long first = (long)whole - (Taps / 2 - 1);
            int phase = (int)((at - whole) * Phases + 0.5) * Taps;
            if (first >= 0 && first + Taps <= track.Length)
            {
                Vector128<float> sum = Vector128<float>.Zero;
                for (int tap = 0; tap < Taps; tap += 8)
                {
                    (Vector128<int> low, Vector128<int> high) = Vector128.Widen(Vector128.LoadUnsafe(ref samples, (nuint)(first + tap)));
                    sum += Vector128.ConvertToSingle(low) * Vector128.LoadUnsafe(ref table, (nuint)(phase + tap));
                    sum += Vector128.ConvertToSingle(high) * Vector128.LoadUnsafe(ref table, (nuint)(phase + tap + 4));
                }
                target[i] = Vector128.Sum(sum);
            }
            else
            {
                float sum = 0;
                for (int tap = 0; tap < Taps; tap++)
                {
                    long index = first + tap;
                    if (index >= 0 && index < track.Length)
                        sum += track[(int)index] * Unsafe.Add(ref table, phase + tap);
                }
                target[i] = sum;
            }
        }
    }
}
