using System.Numerics;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal enum DjTempo { Glide, Before, After, Shared }

internal sealed record DjDecision(string Style, string Tempo, double? BassAt, int Previews)
{
    [System.Text.Json.Serialization.JsonIgnore] internal string? PreviousStyle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool MissingAudio { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Guided { get; init; }
}

internal sealed class DjTrial(string style, DjTempo tempo, double score)
{
    internal string Style { get; } = style;
    internal DjTempo Tempo { get; set; } = tempo;
    internal double Score { get; set; } = score;
    internal double Swap { get; set; } = 0.5;
    internal bool Applied { get; set; }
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
        internal double Gain(int v, double t) => Clip.Tracks[TrackIndex(v)].Volume.At(At(t));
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
        var styles = new (string Name, double Score, DjTempo Tempo)[]
        {
            (Groove, 0.42 + 0.36 * drive / n, DjTempo.After),
            (Bass, swapBass ? 0.32 + 0.46 * bass / n : -1, DjTempo.Before),
            (Calls, 0.22 + 0.65 * rests / n + 0.26 * changes / n, DjTempo.Shared),
            (Bridge, 0.27 + 0.46 * drive / n - 0.35 * harmony, DjTempo.Glide),
            (Break, 0.22 + 0.8 * breaks / n + 0.38 * rests / n, DjTempo.Before),
            (Mash, 0.31 + 0.26 * drive / n + 0.52 * harmony, DjTempo.Shared),
            (Cuts, 0.38 + 0.35 * changes / n + 0.17 * drive / n, DjTempo.After),
            (BlendKeys, 0.32 + 0.95 * harmony, DjTempo.Glide)
        };
        var previous = old.FadeIn?.Dj;
        var ranked = styles.Select(s => (s.Name, Score: s.Score -
                (previous?.Style == s.Name ? 0.55 : previous?.PreviousStyle == s.Name ? 0.23 : 0), s.Tempo))
            .OrderByDescending(s => s.Score);
        foreach (var s in ranked)
            yield return new(s.Name, s.Tempo, s.Score);
    }

    private readonly record struct Pick(int Voice, int Offset, double Period, double Score, DjCell Cell);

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
                if (v == a.Roles.Melody && trial.Style is not (Calls or Mash or BlendKeys)) score -= 0.25;
                if (v == drum && trial.Style is Bridge or Groove) score += i == 0 ? 0.23 : 0;
                else if (i > 0 && a.Notes(a.Roles.Melody, 0) != 0) score += 0.13 - 0.025 * i;
                choices.Add(new(v, i, period, score, cell));
            }
        }

        // Test a solo rhythm against every complementary pair, even across chips.
        // Penalize two oscillators repeating the very same attacks and pitches.
        Pick first = default, second = default;
        double best = double.NegativeInfinity;
        foreach (var x in choices.Where(c => c.Voice == drum))
        {
            if (x.Score > best) (first, second, best) = (x, default, x.Score);
            foreach (var y in choices.Where(c => c.Voice != drum))
            {
                double same = x.Cell.Similarity(y.Cell);
                double extra = y.Score - 0.18 + (x.Offset != y.Offset ? 0.10 : 0)
                    - (y.Voice != a.Roles.Bass && (x.Cell.Notes & y.Cell.Notes) != 0 ? 0.36 * same : 0);
                if (x.Score + extra > best) (first, second, best) = (x, y, x.Score + extra);
            }
        }
        if (first.Voice == 0) return false;
        trial.Score += 0.24 * best;
        foreach (var p in new[] { first, second })
        {
            if (p.Voice == 0) continue;
            double from = a.From + p.Offset * bar;
            double last = p.Voice == a.Roles.Bass || trial.Style == Cuts ? 1 :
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
        double target = trial.Style switch { Groove or Bridge => 0.64, Bass or Break => 0.38, _ => 0.5 };
        double best = double.NegativeInfinity;
        int change = bars / 2;
        for (int i = (int)Math.Ceiling(0.33 * bars); i <= 0.69 * bars; i++)
        {
            double t = (double)i / bars;
            var cell = b.Cell(incoming, t);
            double score = Math.Min(cell.Hits, 6) * 0.07 - Math.Abs(t - target) * 1.8;
            if ((b.Attacks(incoming, t) & 1) != 0) score += 0.38;
            if ((b.Attacks(b.Roles.Drums, t) & 1) != 0) score += 0.24;
            if (b.Notes(incoming, t) == 0 && b.Attacks(incoming, t) == 0) score -= 0.55;
            if (b.Part(t) == DjPart.Break) score -= 0.5;
            if (b.Part(t) != b.Part(t - 1.0 / bars)) score += 0.24;
            if (i % 2 == 0) score += 0.12;
            score += 0.28 * Compatibility(a, bass, b, b.Roles.Melody, t - 0.125 / bars);
            if (a.Clip.Tracks[TrackIndex(bass)].Loop is { } line)
            {
                double phase = (a.At(t) - line.From) / (line.To - line.From);
                if (Math.Abs(phase - Math.Round(phase)) < 0.02) score += 0.27;
            }
            if (score > best) (best, change) = (score, i);
        }
        trial.Swap = (double)change / bars;
        if (!swapBass || bars < 8 || trial.Style == Break ||
            a.Clip.Tracks[TrackIndex(bass)].Loop is not { Dj: true } loop ||
            a.Clip.Bass.Curve.Points.Any(p => p.At >= a.From) ||
            b.Clip.Bass.Curve.Points.Any(p => p.At <= b.At(1))) return null;
        BassReturn? back = null;
        double merit = 0.36;
        for (int i = change + 1; i < bars - 1; i++)
        {
            double t = (double)i / bars;
            double phase = (a.At(t) - loop.From) / (loop.To - loop.From);
            if (Math.Abs(phase - Math.Round(phase)) > 0.02) continue;
            foreach (double length in new[] { 0.5, 1, 2 })
            {
                double stop = t + length / bars;
                if (stop > 1 - 0.5 / bars || a.At(stop) > loop.Until + 1e-6 ||
                    b.Part(t) == DjPart.Refrain || b.Part(stop - 1e-5) == DjPart.Refrain) continue;
                double? fit = FigureFit(a.Clip, bass, loop.From, loop.To - loop.From, length * a.Span / bars,
                    b.Clip, b.Roles.Melody, b.At(t), length * b.Span / bars, a.At(t) - loop.From);
                if (fit is null or < 0.08) continue;
                double score = fit.Value + (b.Cell(incoming, t).Hits < 3 ? 0.18 : 0)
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
                cost += a.Gain(x, t) * b.Gain(y, t) * (1 - Compatibility(a, x, b, y, t));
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

    private static List<Answer> Replies(Deck a, int v, Deck b, int bars, DjTrial trial, double start)
    {
        int n = bars * 4, lead = b.Roles.Melody;
        var options = new List<Answer>();
        for (int i = (int)Math.Ceiling(start * n) + 1; i < n - 1; i++)
        {
            double from = (double)i / n;
            int hits = a.Mask(v, from, 1.0 / n);
            if (hits == 0) continue;
            // Two busy parts may still have room *inside* the beat. Give a
            // single offbeat to the outgoing figure and duck the other lead.
            int incoming = b.Mask(lead, from, 1.0 / n);
            int space = hits & ~incoming;
            if (incoming != 0 && (space != 0 || trial.Style == Cuts))
            {
                double at = from + BitOperations.TrailingZeroCount((uint)(space != 0 ? space : hits)) / (4.0 * n);
                double fit = Compatibility(a, v, b, b.Roles.Bass, at);
                if (fit >= -0.18)
                    options.Add(new(at, at + 0.5 / n, 0.67 - 0.16 * at, 0.15 + fit * 0.35));
            }
            double score = 0;
            int length = trial.Style == Cuts ? 1 : trial.Style == Calls ? 4 : 2;
            for (int j = i; j < Math.Min(n - 1, i + length); j++)
            {
                double t = (double)j / n;
                bool gap = b.Notes(lead, t) == 0;
                bool busy = b.Attacks(lead, t) != 0;
                double fit = Compatibility(a, v, b, b.Roles.Bass, t);
                if (fit < -0.5 || busy && !gap && trial.Style is not (Mash or Cuts or Calls)) break;
                if (a.Notes(v, t) == 0 && a.Attacks(v, t) == 0) break;
                score += (gap ? 0.75 : busy ? -0.18 : 0.32) + 0.55 * fit;
                if (score < 0 && trial.Style != Cuts) continue;
                double value = score / Math.Sqrt(j - i + 1);
                if (b.Attacks(lead, from - 1.0 / n) != 0) value += 0.28;
                if (b.Attacks(lead, (double)(j + 1) / n) != 0) value += 0.15;
                options.Add(new(from, (double)(j + 1) / n, (gap ? 0.92 : 0.73) - 0.23 * from, value));
            }
        }
        int count = Math.Min(bars / 2, trial.Style switch { Calls => 6, Cuts => 5, Break => 1, _ => 3 });
        var selected = new List<Answer>();
        foreach (var answer in options.OrderByDescending(c => c.Fit))
        {
            if (selected.Any(s => answer.From < s.To + 2.0 / n && answer.To > s.From - 2.0 / n)) continue;
            selected.Add(answer);
            if (selected.Count == count) break;
        }
        if (trial.Style == Calls && selected.Count < 2) trial.Score -= 0.6;
        return selected;
    }

    internal static bool Perform(Clip old, Clip next, double start, double end, double anchor, double nextEnd,
        int bars, bool swapBass, DjTrial trial, out BassReturn? trade)
    {
        trade = null;
        if (bars < 4 || Roles(old, start + (end - start) / (2 * bars)) is not { } left ||
            Roles(next, anchor + (nextEnd - anchor) / (2 * bars)) is not { } right) return false;
        var a = new Deck(old, SeparateBass(old, left, start), start, end - start);
        var b = new Deck(next, SeparateBass(next, right, anchor), anchor, nextEnd - anchor);
        if (!Loops(a, b, bars, trial)) return false;
        trade = Exchange(a, b, bars, trial, swapBass);
        double swap = trial.Swap, beat = 0.25 / bars;
        int drum = a.Roles.Drums == a.Roles.Melody ? a.Roles.Bass : a.Roles.Drums;
        int answer = LoopVoices(old).FirstOrDefault(v => v != a.Roles.Bass && v != drum, a.Roles.Melody);
        double drumsAt = drum == a.Roles.Bass ? swap : trial.Style switch
        {
            Bridge => 1 - 2.0 / bars, Break => 0.5, Bass => 0.625, _ => 0.75
        };
        // Finish the first statement at a measured rest or the next lead attack.
        int last = trial.Style is BlendKeys or Mash ? 3 : trial.Style == Break ? 1 : 2;
        double leadAt = Math.Min(last, bars / 2) / (double)bars;
        for (int i = 2; i < leadAt / beat; i++)
            if (a.Notes(a.Roles.Melody, i * beat) == 0 && b.Attacks(b.Roles.Melody, i * beat) != 0)
            {
                leadAt = i * beat;
                break;
            }
        var replies = Replies(a, answer, b, bars, trial, leadAt);
        var responding = old.Tracks[TrackIndex(answer)];
        if (responding.Loop is { Dj: true } figure && a.At(leadAt) <= figure.To &&
            !replies.Any(r => a.At(r.To) > figure.To && a.At(r.From) < figure.Until))
        {
            // No audible repetition. Keep the live melody and score it again.
            responding.Loop = null;
            trial.Score -= 0.18;
            replies = Replies(a, answer, b, bars, trial, leadAt);
        }
        var exit = new Phrase(start, end, DjSide.Exit);
        var entry = new Phrase(anchor, nextEnd, DjSide.Entry);
        for (int i = 0; i < old.Tracks.Count; i++)
        {
            int v = Voice(i);
            Curve fader = old.Tracks[i].Volume;
            if (v == a.Roles.Bass)
            {
                if (swapBass) exit.Switch(fader, swap, 1, 0);
                else exit.Line(fader, (swap - 0.125, 1), (swap + 0.125, 0));
                if (trade is { } back) exit.Pulse(fader, back.From, back.To, 1);
                if (drum == v && swapBass && trial.Style is not (Break or BlendKeys))
                {
                    // This oscillator carries both drums and bass. While the
                    // old low EQ is closed, let only a few noise hits through.
                    int count = 0;
                    for (int k = 4 * bars - 2; k * beat > swap + beat && count < 2; k--)
                    {
                        double t = k * beat;
                        if (trade is { } window && t <= window.To && t + beat >= window.From) continue;
                        int mask = a.Mask(v, t, beat, noiseOnly: true) & ~b.Mask(b.Roles.Drums, t, beat);
                        if (mask == 0) continue;
                        double at = t + BitOperations.TrailingZeroCount((uint)mask) * beat / 4;
                        exit.Pulse(fader, at, at + 0.5 * beat, 0.45 + 0.13 * count++);
                        k -= 3;
                    }
                }
            }
            else if (v == drum)
            {
                exit.Switch(fader, drumsAt, 1, 0);
                // Short high-passed drum fills away from the new kick.
                int hits = 0;
                for (int k = 4 * bars - 2; k * beat > drumsAt + beat; k--)
                {
                    if (a.Attacks(v, k * beat) == 0 || (b.Attacks(b.Roles.Drums, k * beat) & 1) != 0) continue;
                    exit.Pulse(fader, k * beat, (k + (trial.Style == Cuts ? 0.5 : 1)) * beat, 0.42 + 0.12 * hits);
                    if (++hits >= (trial.Style == Cuts ? 3 : 2)) break;
                    k--;
                }
            }
            else if (v == answer || v == a.Roles.Melody)
            {
                exit.Line(fader, (0, 1), (leadAt - beat, 0.95), (leadAt, 0));
                if (v == answer)
                    foreach (var r in replies) exit.Pulse(fader, r.From, r.To, r.Gain);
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
                entry.Line(fader, (0, 0), (leadAt - beat, trial.Style == BlendKeys ? 0.6 : 0.15), (leadAt, 1));
                foreach (var r in replies)
                {
                    entry.Switch(fader, r.From, 1, trial.Style == Mash ? 0.46 : 0.12);
                    entry.Switch(fader, r.To, trial.Style == Mash ? 0.46 : 0.12, 1);
                }
            }
            else if (v == b.Roles.Drums)
                entry.Line(fader, (drumsAt - 2 * beat, 0), (drumsAt - beat, 0.32), (drumsAt, 1));
            else entry.Line(fader, (0, 0), (leadAt, trial.Style == Break ? 0.1 : 0.48), (Math.Max(leadAt + beat, swap), 1));
        }
        if (old.FilterCurve.IsEmpty)
            exit.Line(old.FilterCurve, (0, 0), (swap, 0), (0.875, trial.Style == Break ? 0.5 : 0.17), (1, 0.6));
        trial.Score -= Collisions(a, b, bars);
        return true;
    }
}
