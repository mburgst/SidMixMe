using System.Numerics;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal enum DjTempo { Glide, Before, After, Shared }
internal enum DjTexture { Open, Layered, Counter, Drop, Space, Cycle, Pulse, Solo, Rebuild, Stop, Replace, Ensemble, Lift }

internal sealed record DjDecision(string Style, string Tempo, double? BassAt, int Previews)
{
    [System.Text.Json.Serialization.JsonIgnore] internal string? PreviousStyle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool MissingAudio { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Guided { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Sections { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Guide { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int BreakBeats { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? BreakKind { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DjPartLocks? Locks { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DjShape? Shape { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DjShape? Earlier { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DjUsage Usage { get; init; }
}

internal sealed class DjTrial(string style, DjTempo tempo, double score)
{
    internal string Style { get; } = style;
    internal DjTempo Tempo { get; set; } = tempo;
    internal double InitialScore { get; } = score;
    internal double Score { get; set; } = score;
    internal double Swap { get; set; } = 0.5;
    internal int OutBassTrack { get; set; }
    internal int InBassTrack { get; set; }
    internal bool Applied { get; set; }
    internal DjTexture Texture { get; init; }
    internal double? Landmark { get; set; }
    internal int Guide { get; set; }
    internal int BreakBeats { get; set; }
    internal double? BassTarget { get; init; }
    internal bool Trade { get; set; }
    internal int HintVoice { get; set; }
    internal DjPickup Pickup { get; set; }
    internal bool SkipPickup { get; init; }
    internal bool SkipReturn { get; init; }
    internal bool WideTempo { get; init; }
    internal int ReturnDelay { get; set; }
    internal int ReturnBeats { get; set; }
    internal int? BassSource { get; init; }
    internal List<(int Track, double From, double To)>? Backing { get; set; }
    internal DjShape? Shape { get; set; }
    internal bool Reserve => Texture is DjTexture.Space or DjTexture.Cycle or DjTexture.Pulse or
        DjTexture.Solo or DjTexture.Rebuild or DjTexture.Stop or DjTexture.Replace or DjTexture.Lift;
    internal string? BreakKind => BreakBeats == 0 ? null : Texture switch
    {
        DjTexture.Solo => "Solo", DjTexture.Stop => "Stop", DjTexture.Rebuild => "Build", _ => "Drums"
    };
    internal double BassSeconds { get; set; }
}

internal static partial class DjMix
{
    private const string Groove = "Groove Transfer", Bass = "Bass Exchange", Calls = "Call & Response",
        Bridge = "Drum Bridge", Break = "Breakdown", Mash = "Mashup", Cuts = "Stutter Exit", BlendKeys = "Harmonic Blend";

    // Work in fractions of the shared phrase. Sample the *source* beat for each
    // side, including the phase of a delayed 3/6-beat loop on a 4-beat grid.
    private readonly record struct Deck(Clip Clip, VoiceRoles Roles, double From, double Span)
    {
        internal DjPatterns Grid => Clip.Analysis!.Patterns!;
        internal double At(double t) => From + t * Span;
        internal double Beat(int v, double t)
        {
            double at = At(t);
            if (Clip.Tracks[TrackIndex(v)].Loop is { Dj: true } loop && at >= loop.To && at < loop.Until)
                at = loop.From + (at - loop.From) % (loop.To - loop.From);
            return BeatAt(Clip, at) + 1e-6;
        }
        internal int Notes(int v, double t) => Grid.NotesAt((int)Math.Floor(Beat(v, t)), v);
        internal double Gain(int v, double t)
        {
            int track = TrackIndex(v);
            double at = At(t);
            return Clip.Tracks[track].Volume.At(at) * (Clip.LevelCuts == null ? 1 : Clip.CutFactor(track, at));
        }
        internal int Mask(int v, double t, double beat, bool noiseOnly = false)
        {
            // Project the original sixteenths into one beat of the shared
            // grid. A double-time source may contribute two hits per slot.
            int mask = 0;
            double width = beat * Span * Clip.Analysis!.Bpm!.Value / 60;
            for (int j = 0; j < 4; j++)
            {
                double first = Beat(v, t + j * beat / 4) * 4;
                for (int k = (int)Math.Ceiling(first - 1e-5); k < first + width - 1e-5; k++)
                {
                    var cell = Grid.Cell(k / 16, v);
                    if (((cell.Noise | (noiseOnly ? 0 : cell.Gates)) & (1 << (k & 15))) != 0)
                        mask |= 1 << j;
                }
            }
            return mask;
        }
        internal int Attacks(int v, double t)
        {
            int beat = (int)Math.Floor(Beat(v, t));
            var cell = Grid.Cell(beat / 4, v);
            return ((cell.Gates | cell.Noise) >> (4 * (beat & 3))) & 15;
        }
        internal DjCell Cell(int v, double t) => Grid.Cell((int)Math.Floor(Beat(v, t) / 4), v);
        internal DjPart Part(double t) => Grid.Part((int)Math.Floor((BeatAt(Clip, At(t)) + 1e-6) / 4));
    }

    internal static IEnumerable<DjTrial> Variants(Clip old, Clip next, Match match, bool swapBass)
    {
        if (!Measured(old) || !Measured(next) || match.Bars < 4 ||
            Roles(old, match.Leave) is not { } left || Roles(next, match.Enter) is not { } right) yield break;
        double span = match.Bars * 240 / match.OutBpm;
        double ratio = Beats.Fold(match.OutBpm / match.InBpm);
        var a = new Deck(old, SeparateBass(old, left, match.Leave), match.Leave, span);
        var b = new Deck(next, SeparateBass(next, right, match.Enter), match.Enter, span * ratio);
        double rests = 0, breaks = 0, drive = 0, bass = 0, changes = 0;
        int n = match.Bars * 4;
        for (int i = 0; i < n; i++)
        {
            double t = (i + 0.5) / n;
            if (b.Notes(b.Roles.Melody, t) == 0 || b.Attacks(b.Roles.Melody, t) == 0) rests++;
            if (b.Part(t) == DjPart.Break) breaks++;
            if (a.Attacks(a.Roles.Drums, t) != 0) drive++;
            if (b.Notes(b.Roles.Bass, t) != 0 && a.Notes(a.Roles.Bass, t) != 0) bass++;
            if (i > 0 && b.Notes(b.Roles.Melody, t) != b.Notes(b.Roles.Melody, t - 1.0 / n)) changes++;
        }
        double harmony = FigureFit(old, a.Roles.Bass, a.From, span, span, next, b.Roles.Melody, b.From, b.Span) ?? 0;
        var styles = new (string Name, double Score)[]
        {
            (Groove, 0.42 + 0.36 * drive / n),
            (Bass, swapBass ? 0.32 + 0.46 * bass / n : -1),
            (Calls, 0.22 + 0.65 * rests / n + 0.26 * changes / n),
            (Bridge, 0.27 + 0.46 * drive / n - 0.35 * harmony),
            (Break, 0.22 + 0.8 * breaks / n + 0.38 * rests / n),
            (Mash, 0.31 + 0.26 * drive / n + 0.52 * harmony),
            (Cuts, 0.38 + 0.35 * changes / n + 0.17 * drive / n),
            (BlendKeys, 0.32 + 0.95 * harmony)
        };
        var previous = old.FadeIn?.Dj;
        var ranked = styles.Select(s => (s.Name, Score: s.Score -
                (previous?.Style == s.Name ? 0.55 : previous?.PreviousStyle == s.Name ? 0.23 : 0)))
            .OrderByDescending(s => s.Score);
        foreach (var s in ranked)
            yield return new(s.Name, DjTempo.Glide, s.Score);
    }

    private readonly record struct Pick(int Voice, int Offset, double Period, double Score, DjCell Cell);

    // Promote a 3+6 or 4+8 pair to its common cycle only when both
    // oscillators repeat together. A similar first bar alone is insufficient.
    private static double JointPeriod(Deck a, Pick x, Pick y, double bar)
    {
        if (x.Offset != y.Offset) return 0;
        double period = Math.Max(x.Period, y.Period);
        double ratio = period / Math.Min(x.Period, y.Period);
        double start = x.Offset * bar / a.Span, step = period / a.Span;
        if (Math.Abs(ratio - Math.Round(ratio)) > 0.01 || start + 2 * step > 1.00001) return 0;
        double beats = period * a.Clip.Analysis!.Bpm!.Value / 60;
        int n = (int)Math.Round(beats);
        if (n is not (3 or 4 or 6 or 8 or 12) || Math.Abs(beats - n) > 0.02) return 0;
        int active = 0, distinct = 0;
        for (int i = 0; i < n; i++)
        {
            double at = start + i * step / n;
            int left = a.Attacks(x.Voice, at), right = a.Attacks(y.Voice, at);
            if ((left | right) != 0) active++;
            if (left != right || a.Notes(x.Voice, at) != a.Notes(y.Voice, at)) distinct++;
        }
        bool Repeats(int v)
        {
            int rhythmic = 0, played = 0, matching = 0;
            // A SID figure can repeat over a chord change. Look for one
            // consistent pitch shift across the cycle, never one per note.
            Span<int> shifts = stackalloc int[12];
            shifts.Clear();
            for (int i = 0; i < n; i++)
            {
                double at = start + i * step / n;
                int hits = a.Attacks(v, at), next = a.Attacks(v, at + step);
                if (hits != 0) played++;
                int notes = a.Notes(v, at), other = a.Notes(v, at + step);
                if (hits != next && (hits & next) == 0) continue;
                rhythmic++;
                if (notes == other || (notes & other) != 0) matching++;
                for (int k = 1; k < shifts.Length; k++)
                    if ((((notes << k) | (notes >> (12 - k))) & other) != 0) shifts[k]++;
            }
            if (played < 2 || rhythmic * 4 < 3 * n) return false;
            if (matching * 2 >= n) return true;
            foreach (int equal in shifts)
                if (equal * 3 >= 2 * n) return true;
            return false;
        }
        return active * 2 >= n && distinct > 0 && Repeats(x.Voice) && Repeats(y.Voice) ? period : 0;
    }

    private static bool Loops(Deck a, Deck b, int bars, DjTrial trial)
    {
        int drum = a.Roles.Drums == a.Roles.Melody ? a.Roles.Bass : a.Roles.Drums;
        double bar = a.Span / bars;
        var choices = new List<Pick>();
        for (int v = 1; v <= a.Grid.Voices; v++)
        {
            if (TrackIndex(v) >= a.Clip.Tracks.Count ||
                a.Clip.Tracks[TrackIndex(v)] is not { Loop: null, Mute: false, Gain: > 0 }) continue;
            for (int i = 0; i <= Math.Min(3, bars / 4); i++)
            {
                double offset = (double)i / bars, from = a.At(offset);
                var cell = a.Cell(v, offset);
                if (cell.Hits < 2 || cell.Height is > 0 and < 44 && v != a.Roles.Bass && v != drum) continue;
                double repeat = cell.Similarity(a.Cell(v, offset + 1.0 / bars));
                double period = Period(a.Clip, v, from, a.At(1), bar * (repeat < 0.6 && bars >= 8 ? 2 : 1));
                if (from + 2 * period > a.At(1) + 1e-6) continue;
                double fit = FigureFit(a.Clip, v, from, period, a.Span * 0.5,
                    b.Clip, v == a.Roles.Bass ? b.Roles.Melody : b.Roles.Bass, b.At(offset), b.Span * 0.5) ?? 0;
                if (fit < -0.22 && v != drum && v != a.Roles.Bass) continue;
                double score = repeat * 0.34 + Math.Min(1, cell.Hits / 6.0) * 0.22 + 0.55 * fit;
                if (v == a.Roles.Bass && drum != v) score += 0.42;
                if (v == a.Roles.Bass && offset + period / a.Span >= 0.46) score -= 0.46;
                if (v == a.Roles.Melody && trial.Style is not (Calls or Mash or BlendKeys)) score -= 0.25;
                if (v == drum && trial.Style is Bridge or Groove) score += i == 0 ? 0.23 : 0;
                else if (i > 0 && a.Notes(a.Roles.Melody, 0) != 0) score += 0.13 - 0.025 * i;
                choices.Add(new(v, i, period, score, cell));
            }
        }

        // Test a solo rhythm against every complementary pair, even across chips.
        // Penalize two oscillators repeating the very same attacks and pitches.
        Pick first = default, second = default;
        double best = double.NegativeInfinity, joint = 0;
        bool linked = trial.Texture == DjTexture.Ensemble;
        foreach (var x in choices.Where(c => c.Voice == drum))
        {
            if (trial.BassSource.HasValue && drum == a.Roles.Bass && x.Offset != trial.BassSource) continue;
            if (!linked && (drum == a.Roles.Bass || !trial.BassSource.HasValue) && x.Score > best)
                (first, second, best, joint) = (x, default, x.Score, 0);
            foreach (var y in choices.Where(c => c.Voice != drum))
            {
                if (trial.BassSource.HasValue && drum != a.Roles.Bass &&
                    (y.Voice != a.Roles.Bass || trial.BassSource != y.Offset)) continue;
                double common = JointPeriod(a, x, y, bar);
                if (linked && x.Offset == y.Offset && Measured(a.Clip))
                {
                    // Audition the pair on one native cycle even if its two
                    // individually strongest periods are incommensurate.
                    double unit = 60 / a.Clip.Analysis!.Bpm!.Value;
                    double quality = double.NegativeInfinity;
                    foreach (int beats in new[] { 3, 4, 6, 8, 12 })
                    {
                        double period = unit * beats;
                        if (JointPeriod(a, x with { Period = period }, y with { Period = period }, bar) == 0)
                            continue;
                        // A shorter, transposed fragment may pass the phase
                        // test too. Prefer the actual return of both patterns.
                        int matches = 0;
                        for (int j = 0; j < beats; j++)
                        {
                            double t = (x.Offset * bar + j * unit) / a.Span;
                            double next = t + period / a.Span;
                            if (a.Notes(x.Voice, t) == a.Notes(x.Voice, next)) matches++;
                            if (a.Notes(y.Voice, t) == a.Notes(y.Voice, next)) matches++;
                            if (a.Attacks(x.Voice, t) == a.Attacks(x.Voice, next)) matches++;
                            if (a.Attacks(y.Voice, t) == a.Attacks(y.Voice, next)) matches++;
                        }
                        double fit = matches / (4.0 * beats) - 0.006 * beats;
                        if (Math.Abs(x.Period - period) < 0.01 * unit) fit += 0.06;
                        if (Math.Abs(y.Period - period) < 0.01 * unit) fit += 0.06;
                        if (fit > quality) (quality, common) = (fit, period);
                    }
                }
                if (linked && common == 0) continue;
                double same = x.Cell.Similarity(y.Cell);
                // A compatible upper part must not displace a dedicated
                // bass merely because it repeats on the drum grid.
                double link = drum == a.Roles.Bass || y.Voice == a.Roles.Bass ? 0.47 : 0.08;
                double extra = y.Score - 0.18 + (common > 0 ? link : x.Offset != y.Offset ? 0.10 : 0)
                    - (y.Voice != a.Roles.Bass && (x.Cell.Notes & y.Cell.Notes) != 0 ? 0.36 * same : 0);
                if (x.Score + extra > best) (first, second, best, joint) = (x, y, x.Score + extra, common);
            }
        }
        if (first.Voice == 0) return false;
        if (joint > 0)
        {
            first = first with { Period = joint };
            second = second with { Period = joint };
        }
        trial.Score += 0.24 * best;
        if (joint > 0) trial.Score += 0.17;
        foreach (var p in new[] { first, second })
        {
            if (p.Voice == 0) continue;
            double from = a.From + p.Offset * bar;
            double last = joint > 0 || p.Voice == a.Roles.Bass || trial.Style == Cuts ? 1 :
                p.Voice == drum ? 1 - 0.5 / bars : 1 - 1.0 / bars;
            int cycles = (int)Math.Floor((a.At(last) - from) / p.Period + 1e-6);
            double until = Math.Min(a.At(1), from + Math.Max(2, cycles) * p.Period);
            a.Clip.Tracks[TrackIndex(p.Voice)].Loop = new VoiceLoop(from, from + p.Period, until)
                { CrossfadeMs = 5, Dj = true };
        }
        return true;
    }

    private static double Compatibility(Deck a, int v, Deck b, int w, double t)
    {
        int x = a.Notes(v, t), y = b.Notes(w, t);
        double shift = a.Clip.Semitones - b.Clip.Semitones;
        if (x == 0 || y == 0 || Math.Abs(shift - Math.Round(shift)) > 0.1) return 0;
        return Harmony(x, y, (int)Math.Round(shift));
    }

    private static BassReturn? Exchange(Deck a, Deck b, int bars, DjTrial trial, bool swapBass)
    {
        int bass = a.Roles.Bass, incoming = b.Roles.Bass;
        double target = trial.BassTarget ?? (trial.Style switch
        {
            Groove or Bridge => 0.70, Bass or Break => 0.38, _ => 0.5
        });
        double best = double.NegativeInfinity;
        int change = bars / 2;
        for (int i = (int)Math.Ceiling(0.33 * bars); i <= 0.75 * bars; i++)
        {
            double t = (double)i / bars;
            var cell = b.Cell(incoming, t);
            double score = Math.Min(cell.Hits, 6) * 0.07 - Math.Abs(t - target) * 1.8;
            if (trial.BassTarget.HasValue && Math.Abs(i - target * bars) > 0.51) continue;
            if (trial.WideTempo)
            {
                // A lone first kick gives little support during a large tempo change.
                int anchored = 0;
                for (int j = 0; j < Math.Min(8, (bars - i) * 4); j++)
                {
                    double at = t + j * 0.25 / bars;
                    if (((b.Mask(incoming, at, 0.25 / bars) |
                        b.Mask(b.Roles.Drums, at, 0.25 / bars)) & 1) != 0) anchored++;
                }
                score += 0.08 * anchored - 3.2 * Math.Max(0, 0.5 - t);
            }
            if ((b.Attacks(incoming, t) & 1) != 0) score += 0.38;
            if ((b.Attacks(b.Roles.Drums, t) & 1) != 0) score += 0.24;
            if (b.Notes(incoming, t) == 0 && b.Attacks(incoming, t) == 0) score -= 0.55;
            if (b.Part(t) == DjPart.Break) score -= 0.5;
            if (b.Part(t) != b.Part(t - 1.0 / bars)) score += 0.24;
            if (i % 2 == 0) score += 0.12;
            if (trial.Landmark is double peak)
                score += 0.42 - Math.Min(1.0, Math.Abs(t - peak - 1.0 / bars) * 2.4);
            score += 0.28 * Compatibility(a, bass, b, b.Roles.Melody, t - 0.125 / bars);
            if (a.Clip.Tracks[TrackIndex(bass)].Loop is { } line)
            {
                double phase = (a.At(t) - line.From) / (line.To - line.From);
                if (phase < 1.25) score -= 0.85;
                else if (phase >= 2 - 1e-6) score += 0.15;
                if (Math.Abs(phase - Math.Round(phase)) < 0.02) score += 0.27;
            }
            if (score > best) (best, change) = (score, i);
        }
        trial.Swap = (double)change / bars;
        int attacks = b.Mask(incoming, trial.Swap, 0.25 / bars);
        trial.BassSeconds = (attacks & 1) != 0 ? 0.095 : attacks != 0 ? 0.125 : 0.17;
        if (trial.SkipReturn || !swapBass || bars < 8 || trial.Style == Break && trial.Texture != DjTexture.Replace ||
            a.Clip.Tracks[TrackIndex(bass)].Loop is not { Dj: true } loop ||
            a.Clip.Bass.Curve.Points.Any(p => p.At >= a.From) ||
            b.Clip.Bass.Curve.Points.Any(p => p.At <= b.At(1))) return null;
        if (trial.Texture == DjTexture.Replace) return Replacement(a, b, bars, change, loop);
        BassReturn? back = null;
        double merit = 0.72;
        for (int i = change + 1; i < bars - 1; i++)
        {
            double t = (double)i / bars;
            double phase = (a.At(t) - loop.From) / (loop.To - loop.From);
            if (Math.Abs(phase - Math.Round(phase)) > 0.02) continue;
            foreach (double length in new[] { 1.0, 2.0 })
            {
                double stop = t + length / bars;
                if (stop > 1 - 0.5 / bars || a.At(stop) > loop.Until + 1e-6 ||
                    b.Part(t) == DjPart.Refrain || b.Part(stop - 1e-5) == DjPart.Refrain) continue;
                // A bass reply replaces the entire low band. Demand a hole
                // throughout the reply, or a sparse, static unison pedal.
                int rests = 0;
                bool pedal = true;
                for (int j = 0; j < length * 4; j++)
                {
                    double at = t + j / (4.0 * bars);
                    if (b.Notes(incoming, at) == 0 && b.Attacks(incoming, at) == 0) rests++;
                    var line = b.Cell(incoming, at);
                    pedal &= line.Noise == 0 && line.Hits <= 4 && BitOperations.PopCount(line.Notes) == 1
                        && b.Notes(incoming, at) == a.Notes(bass, at);
                }
                bool pause = rests >= 3 * length;
                if (!pause && !pedal) continue;
                double? fit = FigureFit(a.Clip, bass, loop.From, loop.To - loop.From, length * a.Span / bars,
                    b.Clip, b.Roles.Melody, b.At(t), length * b.Span / bars, a.At(t) - loop.From);
                if (fit is null or < 0.42 || !pause && fit < 0.96) continue;
                double score = fit.Value + (pause ? 0.30 : 0)
                    + (trial.Style == Bass ? 0.14 : 0) + 0.055 * length;
                if (score > merit) (merit, back) = (score, new(t, stop));
            }
        }
        return back;
    }

    // Sample the envelopes after arranging the voices. Register masks tell
    // apart a drum attack and a sustained note even at the same PCM level.
    private static double Collisions(Deck a, Deck b, int bars)
    {
        double cost = 0;
        int n = 4 * bars;
        for (int i = 0; i < n; i++)
        {
            double t = (i + 0.5) / n;
            int x = a.Roles.Melody, y = b.Roles.Melody;
            if (a.Notes(x, t) != 0 && b.Notes(y, t) != 0)
                cost += a.Gain(x, t) * b.Gain(y, t) * Math.Max(0, 0.50 - Compatibility(a, x, b, y, t));
            int bass = a.Gain(a.Roles.Bass, t) >= 0.5 ? a.Roles.Bass : 0;
            if (bass != 0 && b.Gain(y, t) > 0.5)
                cost += Math.Max(0, -Compatibility(a, bass, b, y, t));
            int p = a.Roles.Drums, q = b.Roles.Drums;
            int hits = a.Mask(p, (double)i / n, 1.0 / n), other = b.Mask(q, (double)i / n, 1.0 / n);
            if (hits != 0 && other != 0 && (hits & other) == 0)
                cost += a.Gain(p, t) * b.Gain(q, t);
        }
        return cost / n;
    }

    private readonly record struct Answer(double From, double To, double Gain, double Fit);

    // Prefer a complete statement, then shorten the answer as the incoming
    // tune takes over. A real rest beats ducking a busy phrase mid-note.
    private static List<Answer> Replies(Deck a, int v, Deck b, int bars, DjTrial trial, double start)
    {
        int n = bars * 4, lead = b.Roles.Melody;
        double beat = 1.0 / n;
        var loop = a.Clip.Tracks[TrackIndex(v)].Loop;
        double cycle = loop == null ? 0 : (loop.To - loop.From) * n / a.Span;
        var options = new List<Answer>();
        for (int i = (int)Math.Ceiling(start * n) + 2; i < n - 1; i++)
        {
            double from = i * beat;
            if (a.Mask(v, from, beat) == 0) continue;
            double score = 0;
            int rests = 0, played = 0;
            for (int j = i; j < Math.Min(n - 1, i + 8); j++)
            {
                double t = j * beat;
                bool gap = b.Notes(lead, t) == 0;
                bool busy = b.Mask(lead, t, beat) != 0;
                if (gap) rests++;
                if (a.Notes(v, t) != 0 || a.Mask(v, t, beat) != 0) played++;
                double fit = t < trial.Swap ? Compatibility(a, v, a, a.Roles.Bass, t)
                    : Compatibility(a, v, b, b.Roles.Bass, t);
                if (fit < -0.5) break;
                double blend = Compatibility(a, v, b, lead, t);
                score += (gap ? 0.88 : busy ? -0.14 : 0.28) + 0.50 * fit + 0.24 * blend;
                int length = j - i + 1;
                bool whole = Math.Abs(length - cycle) < 0.02;
                if (!whole && length is not (1 or 2 or 4 or 8) || played * 2 < length) continue;
                if (length == 1 && (from < 0.75 || trial.Style != Cuts && a.Span * beat < 0.30)) continue;
                if (length > 2 && rests * 2 < length && score < -0.12 * length) continue;
                double value = score / length + 0.19 * Math.Log2(length);
                value += (trial.Style == Calls ? 0.88 : 0.56) * Motif(a, v, b, i, length, beat);
                if (whole && loop != null && a.At(from) >= loop.From && a.At((j + 1) * beat) <= loop.Until)
                {
                    double phase = (a.At(from) - loop.From) / (loop.To - loop.From);
                    value += Math.Abs(phase - Math.Round(phase)) < 0.02 ? 0.48 : 0.2;
                }
                if (i % 4 == 0) value += 0.16;
                if (b.Mask(lead, from - beat, beat) != 0) value += 0.13;
                if (b.Mask(lead, (j + 1) * beat, beat) != 0) value += 0.18;
                if (value < 0.12 && trial.Style != Cuts) continue;
                if (trial.Landmark is double peak && from < peak + 4 * beat && (j + 1) * beat > peak) value -= 0.75;
                options.Add(new(from, (j + 1) * beat, (rests * 2 >= length ? 0.95 : 0.79) - 0.19 * from, value));
            }
        }
        int count = Math.Min(bars / 2, trial.Style switch { Calls => 6, Cuts => 5, Break => 1, _ => 4 });
        var selected = new List<Answer>();
        double earliest = start, limit = 8;
        for (int i = 0; i < count; i++)
        {
            double target = start + (1 - start) * (i + 0.5) / count;
            var choices = options.Where(c => c.From >= earliest - 1e-6 && (c.To - c.From) * n <= limit + 1e-6);
            if (!choices.Any()) break;
            var answer = choices.MaxBy(c => c.Fit - 1.8 * Math.Abs(c.From - target)
                + (i == 0 && (c.To - c.From) * n >= 3.99 ? 0.35 : 0));
            selected.Add(answer);
            earliest = answer.To + 2 * beat;
            limit = Math.Min(limit, (answer.To - answer.From) * n);
            if (limit > 4) limit = 4;
            else if (limit > 2 && (i >= count - 2 || trial.Style == Cuts)) limit = 2;
            if (i == count - 2 && trial.Style == Cuts) limit = 1;
        }
        // Reserve a complete pitched reply in the first two bars after
        // the change. Respect the free downbeat and the incoming hook.
        if (bars >= 8 && v != a.Roles.Bass && v != a.Roles.Drums)
        {
            double first = trial.Swap + (trial.Reserve ? 4 : 1) * beat;
            bool Early(Answer r) => r.From >= first - 1e-6 && r.From <= trial.Swap + 8.01 * beat &&
                r.To < 1 - 1.99 * beat && r.To - r.From >= 1.99 * beat && r.Fit > 0.2 &&
                (trial.Landmark is not double hook || r.To <= hook || r.From >= hook + 4 * beat) &&
                a.Notes(v, r.From) != 0 && a.Notes(v, r.From + beat) != 0;
            bool FitsSequence(Answer r)
            {
                double length = r.To - r.From;
                if (length > 4.01 * beat) return false;
                foreach (var other in selected)
                {
                    if (other.To <= r.From - beat && other.To - other.From + 1e-6 < length) return false;
                    if (other.From >= r.To + beat && other.To - other.From > length + 1e-6) return false;
                }
                return true;
            }
            if (!selected.Any(Early))
            {
                var response = options.Where(Early).Where(FitsSequence).OrderByDescending(r => r.Fit +
                    (r.To - r.From >= 3.99 * beat ? 0.18 : 0) - (r.From - first)).FirstOrDefault();
                if (response.Fit > 0)
                {
                    selected.RemoveAll(r => r.From < response.To + beat && r.To > response.From - beat);
                    selected.Add(response);
                    selected.Sort((x, y) => x.From.CompareTo(y.From));
                }
            }
        }
        if (trial.Style == Calls && selected.Count < 2) trial.Score -= 0.6;
        return selected;
    }

    private static (double Lead, double Drums) Handover(Deck a, Deck b, int bars, DjTrial trial, int drum)
    {
        double beat = 0.25 / bars;
        int lead = b.Roles.Melody;
        double ideal = trial.Style switch { BlendKeys or Mash => 3, Break => 1, _ => 2 };
        int last = Math.Max(2, (int)Math.Min(trial.Texture == DjTexture.Layered ? 12 : 8, trial.Swap / beat - 1));
        int at = Enumerable.Range(2, last - 1).MaxBy(i =>
        {
            double t = i * beat;
            int hits = b.Mask(lead, t, beat);
            double score = (hits & 1) != 0 ? 0.7 : hits != 0 ? 0.35 : -0.3;
            if (b.Notes(lead, t) == 0) score -= 0.55;
            if (i % 4 == 0) score += 0.38;
            if (a.Notes(a.Roles.Melody, t) == 0) score += 0.35;
            if (b.Notes(lead, t - beat) == 0) score += 0.22;
            return score + 0.38 * Compatibility(a, a.Roles.Bass, b, lead, t) - 0.15 * Math.Abs(i / 4.0 - ideal);
        });
        if (drum == a.Roles.Bass || b.Roles.Drums == b.Roles.Bass) return (at * beat, trial.Swap);
        double aim = trial.Style switch { Bridge => 0.875, Break => 0.5, Bass => 0.625, _ => 0.75 };
        int first = Math.Max(1, (int)Math.Round(trial.Swap * bars));
        int change = Enumerable.Range(first, bars - first).MaxBy(i =>
        {
            double t = (double)i / bars;
            int hits = b.Mask(b.Roles.Drums, t, beat);
            return ((hits & 1) != 0 ? 0.45 : hits != 0 ? 0.2 : 0) - 1.6 * Math.Abs(t - aim)
                + (a.Mask(drum, t - beat, beat) == 0 ? 0.17 : 0);
        });
        return (at * beat, (double)change / bars);
    }

    // Follow a noise-bearing oscillator past the swap only with its low
    // band closed. End on a bar, before the next deck has fully taken over.
    private static double DrumTail(Deck a, Deck b, int bars, int drum, double swap)
    {
        double beat = 0.25 / bars, last = swap;
        for (int i = (int)Math.Round(swap * bars); i < bars; i++)
        {
            int hits = 0, free = 0;
            for (int j = 0; j < 4; j++)
            {
                double t = (4 * i + j) * beat;
                int noise = a.Mask(drum, t, beat, noiseOnly: true);
                hits += BitOperations.PopCount((uint)noise);
                free += BitOperations.PopCount((uint)(noise & ~b.Mask(b.Roles.Drums, t, beat)));
            }
            if (hits < 2 || free == 0 && last >= swap + 2.0 / bars) break;
            last = (i + 1.0) / bars;
            if (last >= 1 - 0.5 / bars) break;
        }
        return last;
    }

    internal static bool Perform(Clip old, Clip next, double start, double end, double anchor, double nextEnd,
        int bars, bool swapBass, DjTrial trial, out BassReturn? trade)
    {
        trade = null;
        if (bars < 4 || Roles(old, start + (end - start) / (2 * bars)) is not { } left ||
            Roles(next, anchor + (nextEnd - anchor) / (2 * bars)) is not { } right) return false;
        var a = new Deck(old, SeparateBass(old, left, start), start, end - start);
        var b = Guide(new Deck(next, SeparateBass(next, right, anchor), anchor, nextEnd - anchor), trial, bars);
        if (!Loops(a, b, bars, trial)) return false;
        trade = Exchange(a, b, bars, trial, swapBass);
        trial.Trade = trade != null;
        if (trade is { } backAt)
        {
            trial.ReturnDelay = (int)Math.Round((backAt.From - trial.Swap) * bars * 4);
            trial.ReturnBeats = (int)Math.Round((backAt.To - backAt.From) * bars * 4);
        }
        trial.OutBassTrack = TrackIndex(a.Roles.Bass);
        trial.InBassTrack = TrackIndex(b.Roles.Bass);
        double swap = trial.Swap, beat = 0.25 / bars;
        int drum = a.Roles.Drums == a.Roles.Melody ? a.Roles.Bass : a.Roles.Drums;
        int answer = LoopVoices(old).FirstOrDefault(v => v != a.Roles.Bass && v != drum, a.Roles.Melody);
        var (leadAt, drumsAt) = Handover(a, b, bars, trial, drum);
        double tail = swapBass && drum == a.Roles.Bass &&
            !old.Bass.Curve.Points.Any(p => p.At >= start) ? DrumTail(a, b, bars, drum, swap) : swap;
        // A subsequent bass return must leave the preceding snare bridge
        // intact, but its opening ramp cannot overlap the end of that bridge.
        if (trade is { } later)
            tail = Math.Min(tail, later.From - beat >= swap + 4 * beat ? swap + 4 * beat : swap);
        double support = Accompaniment(b, bars, trial, leadAt);
        var replies = Replies(a, answer, b, bars, trial, leadAt);
        bool free = swapBass && trade == null && !old.Bass.Curve.Points.Any(p => p.At >= start);
        if (trial.Texture == DjTexture.Layered && tail > swap + 8 * beat) tail = swap + 8 * beat;
        if (trial.Reserve)
        {
            // Let the new rhythm take a complete bar by itself. Keep the
            // bridge for a weak incoming kick, even if a shorter take scored well.
            bool pulse = b.Mask(b.Roles.Drums, swap, beat) != 0 || b.Mask(b.Roles.Bass, swap, beat) != 0;
            if (pulse)
            {
                int extra = a.Mask(drum, swap, beat, true) & ~b.Mask(b.Roles.Drums, swap, beat);
                tail = extra != 0 ? Math.Min(tail, swap + 4 * beat) : swap;
                drumsAt = swap;
            }
            else tail = Math.Min(tail, swap + 4 * beat);
        }
        double kitEntry = drumsAt;
        if (trial.WideTempo && bars >= 8 && (drum != a.Roles.Bass || free))
        {
            double bridge = BridgeUntil(a, b, drum, bars, swap);
            if (drum == a.Roles.Bass) tail = Math.Max(tail, bridge);
            else drumsAt = Math.Max(drumsAt, bridge);
        }
        double release = drum == a.Roles.Bass ? tail : drumsAt;
        Answer? cycle = trial.Texture is DjTexture.Cycle or DjTexture.Pulse &&
            (drum != a.Roles.Bass || free) ? CycleAnswer(a, b, drum, bars, release, trial.Texture == DjTexture.Pulse) : null;
        bool Protected(Answer r) => trial.Reserve && (r.From < swap + 4 * beat && r.To > swap - beat ||
            r.To > 1 - 2 * beat || cycle is { } call && r.From < call.To + beat && r.To > call.From - beat);
        replies.RemoveAll(Protected);
        var (other, parts) = Counterpart(a, b, bars, answer, drum, leadAt, release, trial, replies, free && !trial.Reserve);
        parts.RemoveAll(Protected);
        if (cycle.HasValue) trial.Score += 0.16;
        if (parts.Count > 0) trial.Score += 0.12;
        var dialogue = replies.Select(r => (Voice: answer, Part: r)).Concat(parts.Select(r => (Voice: other, Part: r)))
            .OrderBy(x => x.Part.From).ToArray();
        var exit = new Phrase(start, end, DjSide.Exit);
        var entry = new Phrase(anchor, nextEnd, DjSide.Entry);
        for (int i = 0; i < old.Tracks.Count; i++)
        {
            int v = Voice(i);
            Curve fader = old.Tracks[i].Volume;
            if (v == drum && cycle is { } comeback) exit.Pulse(fader, comeback.From, comeback.To, comeback.Gain);
            if (v == a.Roles.Bass)
            {
                if (tail > swap)
                    exit.Line(fader, (swap, 1), (swap + beat, 0.72), (tail - beat, 0.58), (tail, 0));
                else if (swapBass) exit.Switch(fader, swap, 1, 0);
                else exit.Line(fader, (swap - 0.125, 1), (swap + 0.125, 0));
                if (trade is { } back) exit.Pulse(fader, back.From, back.To, 1);
                if (v == other)
                    foreach (var r in parts) exit.Pulse(fader, r.From, r.To, r.Gain);
            }
            else if (v == drum)
            {
                if (drumsAt > kitEntry)
                    exit.Line(fader, (kitEntry, 1), (kitEntry + beat, 0.6), (drumsAt - beat, 0.43), (drumsAt, 0));
                else exit.Switch(fader, drumsAt, 1, 0);
                if (trial.Reserve) continue;
                if (v == other)
                {
                    foreach (var r in parts) exit.Pulse(fader, r.From, r.To, r.Gain);
                    continue;
                }
                // Reserve staccato cuts for a requested stutter. Other fills
                // get a pair of beats and end on the next downbeat.
                int hits = 0;
                for (int k = 4 * bars - 2; k * beat > drumsAt + beat; k -= 2)
                {
                    double t = k * beat;
                    if ((a.Mask(v, t, beat) & ~b.Mask(b.Roles.Drums, t, beat)) == 0) continue;
                    bool cut = trial.Style == Cuts;
                    exit.Pulse(fader, t, t + (cut ? 0.5 : 2) * beat, 0.53 - 0.08 * hits);
                    if (++hits >= (cut ? 3 : 1)) break;
                }
            }
            else if (v == answer || v == a.Roles.Melody || v == other && other != 0)
            {
                double hand = trial.Texture == DjTexture.Layered ? leadAt : Math.Min(leadAt, 4 * beat);
                exit.Line(fader, (0, 1), (hand - beat, 0.83), (hand, 0));
                foreach (var (voice, r) in dialogue)
                    if (v == voice) exit.Pulse(fader, r.From, r.To, r.Gain);
            }
            else
            {
                double fit = v == 0 ? 0 : Compatibility(a, v, b, b.Roles.Melody, leadAt);
                exit.Line(fader, (0, 1), (leadAt, fit > 0.3 ? 0.66 : 0.32), (Math.Max(leadAt + beat, fit > 0.3 ? 0.75 : swap), 0));
            }
        }
        for (int i = 0; i < next.Tracks.Count; i++)
        {
            int v = Voice(i);
            Curve fader = next.Tracks[i].Volume;
            if (v == b.Roles.Bass)
            {
                if (swapBass) entry.Switch(fader, swap, 0, 1);
                else entry.Line(fader, (swap - 0.125, 0), (swap + 0.125, 1));
                if (trade is { } back)
                {
                    entry.Switch(fader, back.From, 1, 0);
                    entry.Switch(fader, back.To, 0, 1);
                }
            }
            else if (v == b.Roles.Melody)
            {
                double initial = trial.Texture == DjTexture.Layered ? 0.85 : 0.68;
                if (Compatibility(a, a.Roles.Melody, b, v, 0) < -0.5) initial = 0.47;
                entry.Line(fader, (0, initial), (Math.Min(leadAt, 3 * beat), 1));
                foreach (var (voice, r) in dialogue)
                {
                    double level = Duck(a, voice, b, r, beat, trial.Style == Calls);
                    if (CanYield(a, voice, b, r, beat, trial))
                    {
                        level = 0;
                        trial.Score += 0.045;
                    }
                    if (level >= 0.99) continue;
                    entry.Switch(fader, r.From, 1, level);
                    entry.Switch(fader, r.To, level, 1);
                }
            }
            else if (v == b.Roles.Drums)
                entry.Line(fader, (kitEntry - 2 * beat, 0), (kitEntry - beat, 0.32), (kitEntry, 1));
            else if (trial.Texture == DjTexture.Layered || v == 0)
                entry.Line(fader, (0, 0), (leadAt, trial.Style == Break ? 0.1 : 0.48), (Math.Max(leadAt + beat, swap), 1));
            else
            {
                double arrival = support;
                if (trial.Reserve && trial.Landmark is double hook && arrival >= hook && arrival < hook + 4 * beat)
                    arrival = Math.Min(swap, hook + 4 * beat);
                if (trial.Texture == DjTexture.Rebuild) arrival = Math.Min(1 - 2 * beat, swap + 2 * beat);
                entry.Line(fader, (0, 0), (arrival - beat / 2, 0), (arrival, 0.66), (arrival + beat, 1));
            }
        }
        if (old.FilterCurve.IsEmpty)
            exit.Line(old.FilterCurve, (0, 0), (swap, 0), (0.875, trial.Style == Break ? 0.5 : 0.17), (1, 0.6));
        Hint(a, b, trial, bars);
        CarryRhythm(a, b, trial, drum, bars, free);
        Undercurrent(a, b, drum, bars, trial);
        BreakBeforeSwap(a, b, drum, beat, trial);
        foreach (int v in LoopVoices(old).ToArray())
        {
            double heard = RepeatedBeats(old, v, start, end - start, bars);
            if (heard < 0.25)
            {
                old.Tracks[TrackIndex(v)].Loop = null;
                trial.Score -= 0.42;
            }
            else trial.Score += Math.Min(4, heard) * 0.035;
        }
        trial.Score -= Collisions(a, b, bars) + Arrangement(a, b, trial, bars);
        trial.Score += Continuity(a, b, bars, trial);
        if (trade != null)
        {
            bool repeated = old.FadeIn?.Dj?.Usage.Used(trial.ReturnDelay, trial.ReturnBeats) == true;
            trial.Score += repeated ? -0.22 : 0.14;
        }
        trial.Shape = ShapeOf(a, b, trial, bars);
        trial.Score -= trial.Shape.Value.Repetition(old.FadeIn?.Dj);
        return true;
    }
}
