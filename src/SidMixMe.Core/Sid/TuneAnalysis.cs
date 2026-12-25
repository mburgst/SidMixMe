using SidMixMe.Interop;

namespace SidMixMe.Sid;

/// <param name="Bpm">Null when the tune has no steady beat that can be found.</param>
/// <param name="FirstBeat">Seconds from the start of the tune to a beat.</param>
/// <param name="Key">Such as "Am" or "F#", null when no key stands out.</param>
public sealed record TuneAnalysis(double? Bpm, double FirstBeat, string? Key)
{
    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    // How strongly each step of the scale is felt to belong to a key (Krumhansl and Kessler).
    private static readonly double[] Major = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    private static readonly double[] Minor = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    /// <summary>
    /// Works on the register writes: notes start where a gate opens, and the frequency
    /// registers name the pitch. No sound has to be analysed.
    /// </summary>
    public static TuneAnalysis Of(SidRecording recording)
    {
        List<double> onsets = [];
        double[] pitches = new double[12];
        double tuningX = 0, tuningY = 0;
        var notes = new List<(double Semitone, double Weight)>();
        int voices = recording.Chips.Count * 3;
        var frequency = new int[voices];
        var control = new byte[voices];
        var since = new double[voices];
        foreach (SidWrite write in recording.Writes)
        {
            int voice = write.Register / 7, offset = write.Register % 7;
            if (voice > 2 || offset is not (0 or 1 or 4))
                continue;
            int index = write.Chip * 3 + voice;
            double now = (write.Cycle - recording.StartCycle) / recording.CpuHz;
            // A sounding note counts for as long as it keeps its pitch. Noise has none.
            if (now > since[index] && since[index] >= 0 && (control[index] & 0x81) == 1 && (control[index] & 0x70) != 0 && frequency[index] > 100)
            {
                double semitone = 69 + 12 * Math.Log2(frequency[index] * recording.CpuHz / (1 << 24) / 440);
                double weight = Math.Min(now - since[index], 1);
                notes.Add((semitone, weight));
                tuningX += weight * Math.Cos(2 * Math.PI * semitone);
                tuningY += weight * Math.Sin(2 * Math.PI * semitone);
            }
            since[index] = now;

            if (offset == 0) frequency[index] = (frequency[index] & 0xff00) | write.Value;
            else if (offset == 1) frequency[index] = (frequency[index] & 0xff) | (write.Value << 8);
            else
            {
                if ((write.Value & 1) != 0 && (control[index] & 1) == 0 && now >= 0)
                    onsets.Add(now);
                control[index] = write.Value;
            }
        }

        // The C64 has no fixed concert pitch; notes are taken relative to the tune's own.
        double tuning = Math.Atan2(tuningY, tuningX) / (2 * Math.PI);
        foreach ((double semitone, double weight) in notes)
            pitches[(((int)Math.Round(semitone - tuning) % 12) + 12) % 12] += weight;

        (double? bpm, double beat) = Beat(onsets);
        return new TuneAnalysis(bpm, beat, FindKey(pitches));
    }

    private static (double?, double) Beat(List<double> onsets)
    {
        if (onsets.Count < 16)
            return (null, 0);

        // How well the onsets fall on a grid of beats, halves and quarters.
        double Score(double bpm)
        {
            double period = 60 / bpm;
            double prior = Math.Exp(-0.5 * Math.Pow(Math.Log2(bpm / 125) / 0.6, 2));
            return (Strength(period).Length + Strength(period / 2).Length + 1.5 * Strength(period / 4).Length) * prior;
        }

        (double Length, double Phase) Strength(double period)
        {
            double x = 0, y = 0;
            foreach (double onset in onsets)
            {
                (double sin, double cos) = Math.SinCos(2 * Math.PI * onset / period);
                x += cos;
                y += sin;
            }
            return (Math.Sqrt(x * x + y * y) / onsets.Count, Math.Atan2(y, x) / (2 * Math.PI));
        }

        // The longer the tune, the sharper the peak, so the step follows its length.
        double span = Math.Max(10, onsets[^1] - onsets[0]);
        double best = 0, bestScore = 0;
        for (double bpm = 70; bpm <= 180; bpm += 4 / span)
        {
            double score = Score(bpm);
            if (score > bestScore) (best, bestScore) = (bpm, score);
        }
        for (double step = 2 / span; step > 0.0005; step /= 2)
            foreach (double bpm in new[] { best - step, best + step })
                if (Score(bpm) is var score && score > bestScore) (best, bestScore) = (bpm, score);

        double quarter = Strength(15 / best).Length;
        if (quarter < 0.35)
            return (null, 0);
        double phase = Strength(60 / best).Phase;
        return (best, (phase < 0 ? phase + 1 : phase) * 60 / best);
    }

    private static string? FindKey(double[] pitches)
    {
        if (pitches.Sum() < 2)
            return null;
        (string Name, double Fit) best = ("", 0);
        for (int root = 0; root < 12; root++)
        {
            foreach ((double[] profile, string suffix) in new[] { (Major, ""), (Minor, "m") })
            {
                double fit = Correlation([.. Enumerable.Range(0, 12).Select(i => pitches[(root + i) % 12])], profile);
                if (fit > best.Fit) best = (Names[root] + suffix, fit);
            }
        }
        return best.Fit > 0.6 ? best.Name : null;
    }

    /// <summary>The key after a shift in pitch, rounded to whole semitones.</summary>
    public static string? Shift(string? key, double semitones)
    {
        if (key is null)
            return null;
        bool minor = key.EndsWith('m');
        int root = Array.IndexOf(Names, minor ? key[..^1] : key);
        return root < 0 ? key : Names[((root + (int)Math.Round(semitones)) % 12 + 12) % 12] + (minor ? "m" : "");
    }

    private static double Correlation(double[] a, double[] b)
    {
        double meanA = a.Average(), meanB = b.Average(), ab = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Length; i++)
        {
            ab += (a[i] - meanA) * (b[i] - meanB);
            aa += (a[i] - meanA) * (a[i] - meanA);
            bb += (b[i] - meanB) * (b[i] - meanB);
        }
        return ab / Math.Sqrt(aa * bb + 1e-12);
    }
}
