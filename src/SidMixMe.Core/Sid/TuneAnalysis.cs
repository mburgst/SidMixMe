using System.Buffers;
using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Sid;

/// <summary>One-based oscillator suggestions. SID drivers frequently share one oscillator between roles.</summary>
public sealed record VoiceRoles(int Bass, int Drums, int Melody);

/// <param name="Bpm">Null when the tune has no steady beat that can be found.</param>
/// <param name="FirstBeat">Seconds from the start of the tune to the beat of its first note, which may lie just before the start.</param>
/// <param name="Key">Such as "Am" or "F#", null when no key stands out.</param>
/// <param name="Tuning">Semitones from concert pitch, between -0.5 and 0.5.</param>
public sealed partial record TuneAnalysis(double? Bpm, double FirstBeat, string? Key, double Tuning)
{
    /// <summary>Integrated, gated loudness in LUFS. Null for silence or a register-only scan.</summary>
    public double? Loudness { get; init; }
    /// <summary>Highest absolute sample in either output channel before any faders.</summary>
    public double Peak { get; init; }
    public double MusicEnd { get; init; }
    public double Entry { get; init; }
    public double Exit { get; init; }
    /// <summary>Consistency of note onsets with the beat grid, zero to one.</summary>
    public double Confidence { get; init; }
    // Register-only estimate for browser sorting, using the same weights as
    // the section map. A library scan need not render or measure the PCM.
    public double? GridEnergy { get; init; }
    public string? ContentId { get; init; }
    public VoiceRoles? Roles { get; init; }
    public TuneSections? Sections { get; init; }
    public double? RhythmStart { get; init; }
    public double? RhythmEnd { get; init; }
    internal const double GridSeconds = 90;

    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    // How strongly each step of the scale is felt to belong to a key (Krumhansl and Kessler).
    private static readonly double[] Major = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    private static readonly double[] Minor = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    /// <summary>
    /// Works on the register writes: notes start where a gate opens, and the frequency
    /// registers name the pitch. No sound has to be analysed.
    /// </summary>
    public static TuneAnalysis Of(SidRecording recording) => Of(recording, default, true);

    internal static TuneAnalysis Of(SidRecording recording, CancellationToken cancel, bool parallel)
    {
        cancel.ThrowIfCancellationRequested();
        List<double> onsets = [];
        double[] pitches = new double[12];
        double tuningX = 0, tuningY = 0;
        var notes = new List<(double Semitone, double Weight)>();
        int voices = recording.Chips.Count * 3;
        var noise = new int[voices];
        var strikes = new int[voices];
        var played = new double[voices];
        var pitch = new double[voices];
        var frequency = new int[voices];
        var control = new byte[voices];
        var since = new double[voices];
        var writes = recording.Writes;
        for (int i = 0; i < writes.Length; i++)
        {
            if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
            ref readonly SidWrite write = ref writes[i];
            if (write.Cycle >= recording.EndCycle)
                break;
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
                played[index] += weight;
                pitch[index] += weight * semitone;
                notes.Add((semitone, weight));
                tuningX += weight * Math.Cos(2 * Math.PI * semitone);
                tuningY += weight * Math.Sin(2 * Math.PI * semitone);
            }
            since[index] = now;

            if (offset == 0) frequency[index] = (frequency[index] & 0xff00) | write.Value;
            else if (offset == 1) frequency[index] = (frequency[index] & 0xff) | (write.Value << 8);
            else
            {
                if ((write.Value & 0x80) != 0 && (control[index] & 0x80) == 0) noise[index]++;
                if ((write.Value & 1) != 0 && (control[index] & 1) == 0 && now >= 0)
                {
                    strikes[index]++;
                    onsets.Add(now);
                }
                control[index] = write.Value;
            }
        }

        // The C64 has no fixed concert pitch; notes are taken relative to the tune's own.
        double tuning = Math.Atan2(tuningY, tuningX) / (2 * Math.PI);
        foreach ((double semitone, double weight) in notes)
            pitches[(((int)Math.Round(semitone - tuning) % 12) + 12) % 12] += weight;

        (double? bpm, double beat, double confidence) = Grid(onsets, cancel: cancel, parallel: parallel);
        double duration = Math.Max(0.01, recording.Seconds);
        double capacity = duration * Math.Max(1, voices);
        return new TuneAnalysis(bpm, beat, FindKey(pitches), Math.Round(tuning, 3))
        {
            GridEnergy = Math.Clamp(0.55 * Math.Min(1, strikes.Sum() / (4 * capacity))
                + 0.35 * Math.Min(1, played.Sum() / capacity) + 0.1 * Math.Min(1, noise.Sum() / (4 * duration)), 0, 1),
            Confidence = confidence, Roles = DetectRoles(noise, strikes, played, pitch)
        };
    }

    private static VoiceRoles? DetectRoles(int[] noise, int[] strikes, double[] played, double[] pitch)
    {
        int voices = noise.Length;
        // Noise bursts and frequent gates suggest percussion. Duration-weighted
        // note heights separate a bass from a lead without counting vibrato writes.
        int[] pitched = [.. Enumerable.Range(0, voices).Where(i => played[i] > 0.01)];
        double Height(int i) => pitch[i] / played[i];
        return voices == 0 ? null : new VoiceRoles(
            pitched.Length == 0 ? 1 : 1 + pitched.MinBy(Height),
            1 + Enumerable.Range(0, voices).MaxBy(i => 8.0 * noise[i] + strikes[i] / (played[i] + 1)),
            pitched.Length == 0 ? 2 : 1 + pitched.MaxBy(Height));
    }

    /// <summary>
    /// The beat moved to where it is heard. A SID may take up to 33 ms to open a note, for the
    /// bug in its envelopes, and some players start it with a frame of silence; both differ
    /// from tune to tune. SIDLite is exact enough to measure that, and quick.
    /// </summary>
    public TuneAnalysis AsHeard(SidRecording recording)
    {
        if (Bpm is null)
            return this;
        SidRecording light = recording.With(ChipSound.Default with { Engine = SoundEngine.SidLite });
        using var changes = new BeatChanges();
        var readers = Enumerable.Range(0, light.Chips.Count).Select(c => new ManagedChip.Reader(light, c, 7, LoudnessMeter.Rate)).ToArray();
        short[][] chips = [.. readers.Select(_ => new short[LoudnessMeter.Rate / 10])];
        while (chips.Length != 0)
        {
            int count = chips[0].Length;
            for (int i = 0; i < chips.Length; i++)
                count = Math.Min(count, readers[i].Read(chips[i], default));
            changes.Add(chips, count);
            if (count < chips[0].Length) break;
        }
        return RefineBeat(changes, recording.Seconds);
    }

    /// <summary>Analyse the same chip mix heard by the listener, with the requested chip and filter settings.</summary>
    internal TuneAnalysis Measure(SidRecording recording, CancellationToken cancel,
        AnalysisTiming? timing = null, RenderBudget? budget = null, StemSet? verified = null, OriginalPcm.Lease? shared = null)
    {
        using var changes = new BeatChanges();
        double[] powers = [];
        var (loudness, peak, first, last) = LoudnessMeter.Measure(recording, cancel, p => powers = p,
            Bpm.HasValue ? changes.Add : null, timing, budget, verified, shared);
        long stamp = timing is null ? 0 : Stopwatch.GetTimestamp();
        var grid = RefineBeat(changes, recording.Seconds);
        double end = last > 0 ? Math.Min(last + 0.3, recording.Seconds) : AutoMix.MusicEnd(recording);
        double entry = first, exit = end;
        if (Bpm is double bpm)
        {
            double bar = 240 / bpm;
            entry = Math.Clamp(grid.FirstBeat + Math.Ceiling((first - grid.FirstBeat - 0.1) / bar) * bar, 0, end);
            double phrase = 8 * bar;
            exit = grid.FirstBeat + Math.Floor((end - grid.FirstBeat) / phrase) * phrase;
            if (exit - entry < phrase || end - exit > (end - entry) / 10) exit = end;
        }
        var (rhythmStart, rhythmEnd) = grid.FindRhythm(recording, first, end, cancel);
        if (timing is not null)
        {
            timing.RhythmMs = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            stamp = Stopwatch.GetTimestamp();
        }
        var sections = AnalyseSections(recording, grid.FirstBeat - FirstBeat, cancel, powers, Tuning);
        var patterns = DjPatterns.Measure(recording, grid, cancel);
        if (timing is not null) timing.SectionsMs = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
        return grid with
        {
            Loudness = loudness, Peak = peak, MusicEnd = end, Entry = entry >= exit ? first : entry, Exit = exit,
            RhythmStart = rhythmStart, RhythmEnd = rhythmEnd,
            Sections = sections, Patterns = patterns
        };
    }

    // The global grid alone cannot distinguish a slow introduction from a
    // steady middle section. Look for note attacks aligned in four-bar windows
    // throughout the recording, including the tail beyond the initial grid scan.
    private (double? Start, double? End) FindRhythm(SidRecording recording, double first, double end, CancellationToken cancel)
    {
        if (Bpm is not double bpm || end <= first) return (null, null);
        double quarter = 15 / bpm, span = 64 * quarter;
        var gates = new bool[recording.Chips.Count * 3];
        var bins = new (int OnGrid, int Total)[1 + (int)Math.Ceiling(end / span)];
        foreach (var write in recording.Writes)
        {
            int voice = write.Register / 7;
            if (voice >= 3 || write.Register % 7 != 4) continue;
            cancel.ThrowIfCancellationRequested();
            int index = 3 * write.Chip + voice;
            bool sounding = (write.Value & 1) != 0, attack = sounding && !gates[index];
            gates[index] = sounding;
            if (!attack) continue;
            double now = (write.Cycle - recording.StartCycle) / recording.CpuHz;
            if (now < first || now > end) continue;
            double phase = (now - FirstBeat) / quarter;
            ref var bin = ref bins[(int)(now / span)];
            bin.Total++;
            if (Math.Abs(phase - Math.Round(phase)) < 0.26) bin.OnGrid++;
        }
        double? start = null, stop = null;
        for (int i = 0; i < bins.Length; i++)
        {
            if (bins[i].OnGrid < 4 || bins[i].OnGrid < 0.65 * bins[i].Total) continue;
            start ??= Math.Max(first, i * span);
            stop = Math.Min(end, (i + 1) * span);
        }
        return (start, stop);
    }

    private const int Hop = LoudnessMeter.Rate / 400;

    // Keep only the first 90 s of onset energy. Hops span PCM blocks, so carry
    // the previous sample and the unfinished hop across each boundary.
    internal sealed class BeatChanges : IDisposable
    {
        private const int Limit = (int)(GridSeconds * LoudnessMeter.Rate * 1.003 + Hop);
        public int Count { get; private set; }
        public int Hops { get; private set; }
        private double[]? _values;
        public ReadOnlySpan<double> Values => _values.AsSpan(0, Hops);
        public void Dispose()
        {
            if (_values is not null) ArrayPool<double>.Shared.Return(_values);
            _values = null;
        }
        private int _previous;
        private double _sum;

        public void Add(short[][] chips, int count)
        {
            int limit = Math.Min(count, Limit - Count);
            if (limit > 0) _values ??= ArrayPool<double>.Shared.Rent(Limit / Hop);
            int next = Hop - Count % Hop;
            for (int i = 0; i < limit; i++)
            {
                int sample = chips[0][i];
                for (int chip = 1; chip < chips.Length; chip++) sample += chips[chip][i];
                double change = (sample - _previous) / 32768.0;
                _previous = sample;
                _sum += change * change;
                if (--next != 0) continue;
                next = Hop;
                _values![Hops] = Hops == 0 ? 0 : _sum;
                Hops++;
                _sum = 0;
            }
            Count += count;
        }
    }

    private TuneAnalysis RefineBeat(BeatChanges input, double duration)
    {
        if (Bpm is not double bpm || input.Count == 0)
            return this;
        double seconds = duration * Hop / input.Count;
        var changes = input.Values;
        int hops = Math.Min(changes.Length, (int)(GridSeconds / seconds));

        // Compare 10 ms windows four hops apart. Only the previous four
        // values are needed, even for the longest input.
        const int Window = 4;
        Span<double> loudness = stackalloc double[Window];
        double quarter = 15 / bpm, x = 0, y = 0, sum = 0;
        for (int h = 0; h < hops - Window; h++)
        {
            int slot = h % Window;
            double level = Math.Log(1e-5 + changes[h] + changes[h + 1] + changes[h + 2] + changes[h + 3]);
            if (h < Window) { loudness[slot] = level; continue; }
            double rise = Math.Max(0, level - loudness[slot]);
            loudness[slot] = level;
            int hop = h - Window / 2;
            (double sin, double cos) = Math.SinCos(2 * Math.PI * ((hop + Window / 2) * seconds - FirstBeat) / quarter);
            (x, y, sum) = (x + rise * cos, y + rise * sin, sum + rise);
        }
        if (sum == 0 || Math.Sqrt(x * x + y * y) < 0.2 * sum)
            return this;
        double late = Math.Atan2(y, x) / (2 * Math.PI) * quarter;
        // Late it can be, early hardly.
        if (late < -0.01)
            late += quarter;
        return late < 0.045 ? this with { FirstBeat = FirstBeat + late } : this;
    }

    /// <param name="onsets">When a note starts in any voice, in order.</param>
    internal static (double? Bpm, double FirstBeat) Beat(List<double> onsets)
    {
        var (bpm, beat, _) = Grid(onsets);
        return (bpm, beat);
    }

    // At most one extra worker across the whole library, even when several
    // background jobs are measuring independent tunes.
    private static int _gridHelper;

    private static (double? Bpm, double FirstBeat, double Confidence) Grid(List<double> onsets, int minimum = 16,
        CancellationToken cancel = default, bool parallel = false)
    {
        if (onsets.Count < minimum)
            return (null, 0, 0);

        // Keep exactly the same order of floating-point operations for every
        // candidate. Only the winning quarter needs its phase.
        var angles = new double[onsets.Count];
        for (int i = 0; i < angles.Length; i++) angles[i] = 2 * Math.PI * onsets[i];

        // How well the onsets fall on a grid of beats, halves and quarters.
        double Score(double bpm)
        {
            double period = 60 / bpm;
            double prior = Math.Exp(-0.5 * Math.Pow(Math.Log2(bpm / 125) / 0.6, 2));
            return (Strength(period).Length + Strength(period / 2).Length + 1.5 * Strength(period / 4).Length) * prior;
        }

        (double Length, double Phase) Strength(double period, bool includePhase = false)
        {
            double x = 0, y = 0;
            foreach (double angle in angles)
            {
                (double sin, double cos) = Math.SinCos(angle / period);
                x += cos;
                y += sin;
            }
            return (Math.Sqrt(x * x + y * y) / angles.Length, includePhase ? Math.Atan2(y, x) / (2 * Math.PI) : 0);
        }

        // The longer the tune, the sharper the peak, so the step follows its length.
        double span = Math.Max(10, onsets[^1] - onsets[0]);
        double increment = 4 / span;
        (double Bpm, double Score) Search(double from, double until)
        {
            (double Bpm, double Score) winner = default;
            for (double bpm = from; bpm < until && bpm <= 180; bpm += increment)
            {
                cancel.ThrowIfCancellationRequested();
                double score = Score(bpm);
                if (score > winner.Score) winner = (bpm, score);
            }
            return winner;
        }
        double best, bestScore;
        if (parallel && Environment.ProcessorCount >= 4 && span * angles.Length >= 15000 &&
            Interlocked.CompareExchange(ref _gridHelper, 1, 0) == 0)
        {
            try
            {
                // Continue the same additive sequence on the second worker.
                // Starting at exactly 125 would change rounding and tie breaks.
                double split = 70;
                while (split < 125) split += increment;
                (double Bpm, double Score) early = default, late = default;
                Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancel },
                    () => early = Search(70, split), () => late = Search(split, 181));
                (best, bestScore) = late.Score > early.Score ? late : early;
            }
            finally { Volatile.Write(ref _gridHelper, 0); }
        }
        else (best, bestScore) = Search(70, 181);
        for (double step = 2 / span; step > 0.0005; step /= 2)
            foreach (double bpm in new[] { best - step, best + step })
                if (Score(bpm) is var score && score > bestScore) (best, bestScore) = (bpm, score);

        // The notes lie on quarters of the beat. The phase of the beats themselves would be
        // drawn aside by every note between them.
        double quarter = 15 / best, period = 60 / best;
        (double strength, double phase) = Strength(quarter, includePhase: true);
        if (strength < 0.35)
            return (null, 0, 0);
        double grid = phase * quarter;
        int Place(double onset) => (int)(((long)Math.Round((onset - grid) / quarter) % 4 + 4) % 4);

        // Which of the four is the beat: where most notes are, and where a tune begins,
        // with its first note and with the first two together.
        var weight = new double[4];
        foreach (double onset in onsets)
            weight[Place(onset)] += 1.0 / onsets.Count;
        weight[Place(onsets[0])] += 0.1;
        int chord = Enumerable.Range(1, onsets.Count - 1).FirstOrDefault(i => onsets[i] - onsets[i - 1] < 0.005);
        if (chord > 0)
            weight[Place(onsets[chord])] += 0.1;
        double beat = grid + Array.IndexOf(weight, weight.Max()) * quarter;
        // The first note begins the first bar; it may come a little before its beat.
        return (best, beat + Math.Round((onsets[0] - beat) / period) * period, Math.Min(1, strength));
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
