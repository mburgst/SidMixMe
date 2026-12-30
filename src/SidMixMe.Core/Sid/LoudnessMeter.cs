namespace SidMixMe.Sid;

/// <summary>K-weight the two output channels, then gate 400 ms windows at -70 LUFS
/// and 10 LU below the preliminary integrated loudness. Peak is measured unfiltered.</summary>
internal static class LoudnessMeter
{
    internal const int Rate = 44100;
    private const int Step = Rate / 10;
    private const double Offset = -0.691;
    private static double Power(double lufs) => Math.Pow(10, (lufs - Offset) / 10);

    // K-weighting at 44.1 kHz. Keep both filter states across block boundaries.
    internal struct Weight
    {
        private double _s1, _s2, _h1, _h2;

        public double Energy(double sample)
        {
            double shelf = sample + 1.663655113256021 * _s1 - 0.712595428073225 * _s2;
            double high = 1.530841230050347 * shelf - 2.650979995154729 * _s1 + 1.169079079921587 * _s2
                + 1.989169673629795 * _h1 - 0.9891990357870394 * _h2;
            double value = high - 2 * _h1 + _h2;
            (_s2, _s1, _h2, _h1) = (_s1, shelf, _h1, high);
            return value * value;
        }
    }

    public static (double? Loudness, double Peak, double First, double Last) Measure(short[][] chips, double duration, CancellationToken cancel,
        Action<double[]>? levels = null) => Measure(chips, duration, cancel, levels, null, null);

    /// <summary>One tenth of a second of PCM per SID, regardless of tune length.</summary>
    public static (double? Loudness, double Peak, double First, double Last) Measure(SidRecording recording, CancellationToken cancel,
        Action<double[]>? levels = null, Action<short[][], int>? samples = null)
    {
        cancel.ThrowIfCancellationRequested();
        int chips = recording.Chips.Count;
        return Measure([.. Enumerable.Range(0, chips).Select(_ => new short[Step])], recording.Seconds, cancel, levels,
            [.. Enumerable.Range(0, chips).Select(c => new ManagedChip.Reader(recording, c, 7, Rate))], samples);
    }

    private static (double? Loudness, double Peak, double First, double Last) Measure(short[][] chips, double duration,
        CancellationToken cancel, Action<double[]>? levels, ManagedChip.Reader[]? readers, Action<short[][], int>? samples)
    {
        if (chips.Length == 0) return default;
        int count = 0, available = chips.Min(c => c.Length);
        double peak = 0;
        var left = new Weight();
        var right = new Weight();
        List<double> blocks = [];
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            int start = readers is null ? count : 0;
            int length = Math.Min(available - start, Step);
            if (readers is not null)
                for (int chip = 0; chip < readers.Length; chip++)
                    length = Math.Min(length, readers[chip].Read(chips[chip], cancel));
            if (length == 0) break;
            samples?.Invoke(chips, length);
            double sum = 0;
            for (int i = start; i < start + length; i++)
            {
                double l = chips[0][i] / 32768.0, r = l;
                // Same panning as MixPlan. A single SID plays in both channels.
                if (chips.Length > 1)
                {
                    double b = chips[1][i] / 32768.0, c = chips.Length > 2 ? chips[2][i] / 65536.0 : 0;
                    (l, r) = (0.75 * l + 0.35 * b + c, 0.35 * l + 0.75 * b + c);
                }
                peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
                sum += left.Energy(l) + right.Energy(r);
            }
            blocks.Add(sum / length);
            count += length;
            if (length < Step) break;
        }

        if (count == 0) return default;
        double[] energy = [.. blocks];
        levels?.Invoke(energy);
        double gated = IntegratedPower(energy, count);
        if (gated <= 0) return (null, peak, 0, 0);
        // Keep quiet tails and the attack while excluding the chip's noise floor.
        double active = Math.Max(Power(-70), gated * 0.0001);
        double seconds = duration * Step / count;
        return (ToLufs(gated), peak, Array.FindIndex(energy, p => p > active) * seconds,
            Math.Min(duration, (Array.FindLastIndex(energy, p => p > active) + 1) * seconds));
    }

    internal static double ToLufs(double power) => Offset + 10 * Math.Log10(power);

    internal static double IntegratedPower(double[] energy, long count)
    {
        // Do not count the common short final fragment as another complete window.
        int windows = Math.Max(1, checked((int)(count / Step)) - 3);
        double[] powers = new double[windows];
        for (int w = 0; w < windows; w++)
        {
            int length = Math.Min(4, energy.Length - w);
            for (int n = 0; n < length; n++)
                powers[w] += energy[w + n] / length;
        }
        double absolute = Power(-70);
        double MeanAbove(double gate) => powers.Where(p => p > gate).DefaultIfEmpty().Average();
        return MeanAbove(Math.Max(absolute, MeanAbove(absolute) / 10));
    }
}
