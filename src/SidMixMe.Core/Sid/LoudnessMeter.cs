using System.Diagnostics;
using SidMixMe.Audio;

namespace SidMixMe.Sid;

// Optional wall times for the analysis benchmark. Keep the clock out of
// the normal audio path and report independent chip jobs as elapsed time.
internal sealed class AnalysisTiming
{
    internal double ChipSetupMs, EmulationMs, OnsetsMs, MeterMs, RhythmMs, SectionsMs;
    internal bool ReusedPcm;
}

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
        internal readonly void SaveState(BinaryWriter writer)
        {
            writer.Write(_s1);
            writer.Write(_s2);
            writer.Write(_h1);
            writer.Write(_h2);
        }

        internal void LoadState(BinaryReader reader)
        {
            _s1 = reader.ReadDouble();
            _s2 = reader.ReadDouble();
            _h1 = reader.ReadDouble();
            _h2 = reader.ReadDouble();
            if (!double.IsFinite(_s1) || !double.IsFinite(_s2) || !double.IsFinite(_h1) || !double.IsFinite(_h2))
                throw new InvalidDataException("Invalid K-weighting history.");
        }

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

    /// <summary>The meter consumes one tenth of a second per SID per block.
    /// A shared original, when available, has a separate memory budget.</summary>
    public static (double? Loudness, double Peak, double First, double Last) Measure(SidRecording recording, CancellationToken cancel,
        Action<double[]>? levels = null, Action<short[][], int>? samples = null,
        AnalysisTiming? timing = null, RenderBudget? budget = null, StemSet? verified = null, OriginalPcm.Lease? shared = null)
    {
        cancel.ThrowIfCancellationRequested();
        long stamp = timing is null ? 0 : Stopwatch.GetTimestamp();
        int chips = recording.Chips.Count;
        var blocks = new short[chips][];
        // A clipped residual cannot prove the original waveform. Check every
        // chip before consuming a block and re-emulate if the sum is ambiguous.
        bool reuse = verified != null && CanReconstruct(verified, recording, cancel);
        if (timing != null) timing.ReusedPcm = reuse;
        var readers = reuse ? null : new IChipReader[chips];
        for (int chip = 0; chip < chips; chip++)
        {
            blocks[chip] = new short[Step];
            if (readers != null) readers[chip] = shared?.Reader(chip) ?? new ManagedChip.Reader(recording, chip, 7, Rate);
        }
        if (timing is not null) timing.ChipSetupMs = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
        return Measure(blocks, recording.Seconds, cancel, levels, readers, samples, timing, budget, reuse ? verified : null);
    }

    private static bool CanReconstruct(StemSet sound, SidRecording source, CancellationToken cancel)
    {
        if (sound.DisplayOnly || sound.IsLive || sound.Seconds != source.Seconds || sound.TrackCount != 4 * source.Chips.Count)
            return false;
        for (int first = 0; first < sound.TrackCount; first += 4)
        {
            cancel.ThrowIfCancellationRequested();
            using var rest = sound.ReadTrack(first + 3);
            if (rest.Samples.IndexOfAny(short.MinValue, short.MaxValue) >= 0) return false;
        }
        return true;
    }

    private static void Original(StemSet sound, int chip, int start, Span<short> target)
    {
        int first = chip * 4;
        using var a = sound.ReadTrack(first);
        using var b = sound.ReadTrack(first + 1);
        using var c = sound.ReadTrack(first + 2);
        using var r = sound.ReadTrack(first + 3);
        var x = a.Samples.Slice(start, target.Length);
        var y = b.Samples.Slice(start, target.Length);
        var z = c.Samples.Slice(start, target.Length);
        var residual = r.Samples.Slice(start, target.Length);
        for (int i = 0; i < target.Length; i++)
            target[i] = (short)(x[i] + y[i] + z[i] + residual[i]);
    }

    private static (double? Loudness, double Peak, double First, double Last) Measure(short[][] chips, double duration,
        CancellationToken cancel, Action<double[]>? levels, IChipReader[]? readers, Action<short[][], int>? samples,
        AnalysisTiming? timing = null, RenderBudget? budget = null, StemSet? ready = null)
    {
        if (chips.Length == 0) return default;
        int count = 0, available = chips.Min(c => c.Length);
        double peak = 0;
        var left = new Weight();
        var right = new Weight();
        var blocks = new List<double>(Math.Clamp((int)(duration * 10) + 2, 0, 36000));
        // Independent SID instances may advance concurrently. Only the owner
        // does the stereo sum, K-weighting and onset updates, in sample order.
        var counts = new int[chips.Length];
        bool Read(int chip)
        {
            counts[chip] = readers![chip].Read(chips[chip], cancel);
            return false;
        }
        Func<int, bool> read = Read;
        // A single SID or a reconstructed mix has no independently runnable
        // readers. Let one pool job yield at each block, so pressure and queued
        // playback work take effect without a round trip to the waiting caller.
        if (budget is not null && (ready != null || readers is { Length: 1 }))
            RenderPool.Run(1, budget, cancel, Block, analysis: true);
        else
            while (Block(0)) { }

        bool Block(int _)
        {
            cancel.ThrowIfCancellationRequested();
            int start = ready is null && readers is null ? count : 0;
            int length = Math.Min(available - start, Step);
            long stamp = timing is null ? 0 : Stopwatch.GetTimestamp();
            if (ready != null)
            {
                length = Math.Min(ready.Frames - count, Step);
                for (int chip = 0; chip < chips.Length; chip++)
                    Original(ready, chip, count, chips[chip].AsSpan(0, length));
            }
            else if (readers is not null)
            {
                if (readers.Length == 1) Read(0);
                else RenderPool.Run(readers.Length, budget ?? RenderPool.Default, cancel, read, analysis: true);
                length = counts[0];
                for (int chip = 1; chip < counts.Length; chip++) length = Math.Min(length, counts[chip]);
            }
            if (timing is not null)
            {
                timing.EmulationMs += Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                stamp = Stopwatch.GetTimestamp();
            }
            if (length == 0) return false;
            samples?.Invoke(chips, length);
            if (timing is not null)
            {
                timing.OnsetsMs += Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                stamp = Stopwatch.GetTimestamp();
            }
            double sum = 0;
            if (chips.Length == 1)
            {
                // Both channels have exactly the same filter history. Add the
                // same energy twice to preserve the order of the stereo sum.
                foreach (short value in chips[0].AsSpan(start, length))
                {
                    double sample = value / 32768.0;
                    peak = Math.Max(peak, Math.Abs(sample));
                    double power = left.Energy(sample);
                    sum += power + power;
                }
            }
            else for (int i = start; i < start + length; i++)
            {
                double a = chips[0][i] / 32768.0, b = chips[1][i] / 32768.0;
                double c = chips.Length > 2 ? chips[2][i] / 65536.0 : 0;
                double l = 0.75 * a + 0.35 * b + c, r = 0.35 * a + 0.75 * b + c;
                peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
                sum += left.Energy(l) + right.Energy(r);
            }
            if (timing is not null) timing.MeterMs += Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            blocks.Add(sum / length);
            count += length;
            return length == Step;
        }

        if (count == 0) return default;
        long gateStart = timing is null ? 0 : Stopwatch.GetTimestamp();
        double[] energy = [.. blocks];
        levels?.Invoke(energy);
        double gated = IntegratedPower(energy, count);
        if (timing is not null) timing.MeterMs += Stopwatch.GetElapsedTime(gateStart).TotalMilliseconds;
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
