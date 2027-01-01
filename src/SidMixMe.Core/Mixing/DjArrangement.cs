using System.Numerics;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    // Choose a line that can make the new tune recognisable while its
    // low EQ is closed. A SID's nominal lead can be resting at this cue.
    private static Deck Guide(Deck b, DjTrial trial, int bars)
    {
        int n = 4 * bars;
        int lead = b.Roles.Melody;
        double best = double.NegativeInfinity;
        for (int v = 1; v <= b.Grid.Voices; v++)
        {
            if (v == b.Roles.Bass || TrackIndex(v) >= b.Clip.Tracks.Count ||
                b.Clip.Tracks[TrackIndex(v)] is not { Mute: false, Gain: > 0 }) continue;
            int notes = 0, movement = 0, first = n, last = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (i + 0.5) / n;
                int pitch = b.Notes(v, t);
                if (pitch == 0) continue;
                if (pitch != last) movement++;
                last = pitch;
                notes++;
                first = Math.Min(first, i);
            }
            if (notes == 0) continue;
            var cell = b.Cell(v, (double)first / n);
            double merit = (double)(notes + movement) / n + (v == b.Roles.Melody ? 0.52 : 0)
                - Math.Min(first, 8) * 0.12 - 0.04 * BitOperations.PopCount(cell.Noise)
                - (cell.Height is > 0 and < 44 ? 0.45 : 0);
            if (trial.Texture == DjTexture.Counter && v != b.Roles.Melody) merit += 1.15;
            if (merit > best) (best, lead) = (merit, v);
        }
        trial.Guide = lead;
        if (lead != b.Roles.Melody) trial.Landmark = null;
        return b with { Roles = b.Roles with { Melody = lead } };
    }

    // Work in the two original registers and compare attacks on the shared
    // grid. A quiet offbeat an octave away rarely calls for any ducking.
    private static double Duck(Deck a, int voice, Deck b, Answer r, double beat, bool calls)
    {
        int lead = b.Roles.Melody;
        double risk = 0;
        int sounding = 0;
        for (double t = r.From; t < r.To - beat / 2; t += beat)
        {
            if (b.Notes(lead, t) == 0) continue;
            sounding++;
            double chord = Compatibility(a, voice, b, lead, t);
            double distance = Math.Abs(a.Cell(voice, t).Height + a.Clip.Semitones -
                b.Cell(lead, t).Height - b.Clip.Semitones);
            int x = a.Mask(voice, t, beat), y = b.Mask(lead, t, beat);
            double together = (double)BitOperations.PopCount((uint)(x & y)) /
                Math.Max(1, BitOperations.PopCount((uint)(x | y)));
            risk += 0.48 * (1 - chord) + 0.27 * Math.Max(0, 1 - distance / 14) + 0.25 * together;
        }
        // A genuine rest can be closed completely without cutting a note.
        if (sounding == 0) return calls ? 0.1 : 1;
        static double Level(Deck deck, int v) =>
            deck.Clip.Gain * deck.Clip.Tracks[TrackIndex(v)].Gain * deck.Clip.LevelFactor;
        double relative = r.Gain * Level(a, voice) / Math.Max(0.01, Level(b, lead));
        double amount = (risk / sounding - 0.26) * Math.Clamp(relative, 0.25, 1.35);
        return Math.Clamp(1 - amount, 0.34, 1);
    }

    // In the gaps between answers another oscillator can pick up the rhythm.
    // On a combined bass/drum voice this is strictly an upper-band reply.
    private static (int Voice, List<Answer> Parts) Counterpart(Deck a, Deck b, int bars, int main,
        int drum, double start, double release, DjTrial trial, List<Answer> replies, bool filtered)
    {
        double beat = 0.25 / bars;
        int best = 0;
        List<Answer> parts = [];
        double value = 0;
        for (int v = 1; v <= a.Grid.Voices; v++)
        {
            if (v == main || TrackIndex(v) >= a.Clip.Tracks.Count ||
                a.Clip.Tracks[TrackIndex(v)] is not { Mute: false, Gain: > 0 }) continue;
            bool rhythm = v == drum || v == a.Roles.Bass;
            if (rhythm && (!filtered || v != drum)) continue;
            double earliest = rhythm ? Math.Max(release, trial.Swap) : start;
            List<Answer> choices = [];
            for (int i = (int)Math.Ceiling(earliest / beat) + 1; i < 4 * bars - 1; i++)
            {
                double t = i * beat;
                int length = i % 4 == 0 && t < 0.8 ? 4 : 2;
                double to = t + length * beat;
                if (to > 1 || replies.Any(r => r.From < to + beat / 2 && r.To > t - beat / 2)) continue;
                int hits = a.Mask(v, t, beat, noiseOnly: rhythm);
                if (hits == 0) continue;
                double score = 0;
                for (int k = 0; k < length; k++)
                {
                    double at = t + k * beat;
                    if (rhythm)
                    {
                        int noise = a.Mask(v, at, beat, true);
                        if ((noise & ~b.Mask(b.Roles.Drums, at, beat)) != 0) score += 1;
                    }
                    else
                    {
                        if (a.Notes(v, at) == 0) continue;
                        double harmony = Compatibility(a, v, b, b.Roles.Melody, at);
                        if (harmony < -0.5 || Compatibility(a, v, b, b.Roles.Bass, at) < -0.5)
                        {
                            score = -1;
                            break;
                        }
                        score += 0.45 + harmony;
                    }
                }
                if (score >= length * 0.35)
                    choices.Add(new(t, to, rhythm ? 0.56 : 0.68, score / length + (i % 4 == 0 ? 0.16 : 0)));
            }
            List<Answer> chosen = [];
            foreach (var r in choices.OrderByDescending(c => c.Fit))
            {
                if (chosen.Any(x => x.To + 2 * beat > r.From && x.From < r.To + 2 * beat)) continue;
                chosen.Add(r);
                if (chosen.Count >= (trial.Texture == DjTexture.Layered ? 3 : 2)) break;
            }
            double merit = chosen.Sum(c => c.Fit);
            if (merit > value) (best, parts, value) = (v, chosen, merit);
        }
        return (best, parts);
    }

    // Breaks are anchored to the swap. A stop needs an answering attack,
    // a solo needs an actual pitched figure. Only the pulse variants require
    // continuous drums. Do not mask an accidental dropout as a planned stop.
    private static void BreakBeforeSwap(Deck a, Deck b, int drum, double beat, DjTrial trial)
    {
        bool solo = trial.Texture == DjTexture.Solo, stop = trial.Texture == DjTexture.Stop;
        int length = trial.Texture switch
        {
            DjTexture.Stop => 1,
            DjTexture.Rebuild => 4,
            DjTexture.Solo or DjTexture.Pulse or DjTexture.Lift => 2,
            _ when trial.Style == Break => 2,
            DjTexture.Drop => 1,
            _ => 0
        };
        double end = trial.Swap, from = end - length * beat;
        if (length == 0 || from < 2 * beat) return;
        int attack = b.Mask(b.Roles.Bass, end, beat) | b.Mask(b.Roles.Drums, end, beat);
        bool lift = trial.Texture == DjTexture.Lift;
        if (attack == 0 || lift && ((attack & 1) == 0 ||
            b.Notes(b.Roles.Melody, end) == 0 || b.Mask(b.Roles.Melody, end, beat) == 0)) return;
        if (stop && ((attack & 1) == 0 || a.Span * beat > 0.55 ||
            b.Notes(b.Roles.Melody, end - 0.5 * beat) != 0 && b.Part(end) == b.Part(end - beat))) return;
        if (solo)
        {
            var figure = b.Cell(b.Roles.Melody, from);
            if (BitOperations.PopCount(figure.Notes) < 2 || figure.Hits < 3) return;
        }
        for (int j = 0; j < length; j++)
        {
            double at = from + j * beat;
            if (solo && (b.Notes(b.Roles.Melody, at + beat / 2) == 0 ||
                b.Gain(b.Roles.Melody, at + beat / 2) < 0.3)) return;
            if (!stop && !solo && (a.Mask(drum, at, beat) | a.Mask(a.Roles.Bass, at, beat)) == 0) return;
        }
        bool changed = false;
        foreach (var deck in new[] { a, b })
        {
            bool outgoing = deck.Clip == a.Clip;
            var side = outgoing ? DjSide.Exit : DjSide.Entry;
            var phrase = new Phrase(deck.From, deck.At(1), side);
            for (int i = 0; i < deck.Clip.Tracks.Count; i++)
            {
                int v = Voice(i);
                if (solo && !outgoing && v == deck.Roles.Melody) continue;
                if (!stop && !solo && (v == deck.Roles.Bass || !lift && v == 0 ||
                    v == (outgoing ? drum : deck.Roles.Drums) && v != deck.Roles.Melody &&
                    (!lift || outgoing || deck.Notes(v, from) == 0))) continue;
                var curve = deck.Clip.Tracks[i].Volume;
                double ramp = Math.Min(beat * 0.1, 0.018 / deck.Span);
                // Let the hook take the downbeat alone with the rhythm.
                // Restore other upper parts at their next attack, within a bar.
                double resume = end;
                if (lift && !outgoing && v > 0 && v != deck.Roles.Melody && v != deck.Roles.Drums)
                {
                    for (int j = 1; j <= 4 && end + j * beat < 1; j++)
                        if (deck.Mask(v, end + j * beat, beat) != 0) { resume = end + j * beat; break; }
                }
                double before = curve.At(deck.At(from - ramp)), after = curve.At(deck.At(resume));
                if (!solo && !stop && resume == end && !Enumerable.Range(0, length)
                    .Any(k => curve.At(deck.At(from + (k + 0.5) * beat)) > 0.12)) continue;
                curve.Points.RemoveAll(p => p.Dj == side && p.At >= deck.At(from - ramp) - 1e-8 &&
                    p.At <= deck.At(resume) + 1e-8);
                phrase.Line(curve, (from - ramp, before), (from, 0), (resume - ramp, 0), (resume, after));
                changed = true;
            }
        }
        if (changed) trial.BreakBeats = length;
    }

    // Count only the repeated portion, with both faders open and measured
    // notes or attacks. The first pass of a loop plays the live source.
    internal static double RepeatedBeats(Clip clip, int voice, double from, double span, int bars)
    {
        var track = clip.Tracks[TrackIndex(voice)];
        if (track.Loop is not { Dj: true } loop || track.Mute || track.Gain <= 0) return 0;
        double step = span / (16 * bars);
        int open = 0;
        for (double at = loop.To + step / 2; at < loop.Until && at < from + span; at += step)
        {
            if (track.Volume.At(at) * track.Gain * Math.Min(1, (from + span - at) / (4 * step)) < 0.3) continue;
            double source = loop.From + (at - loop.From) % (loop.To - loop.From);
            int k = (int)Math.Floor(BeatAt(clip, source) * 4);
            var grid = clip.Analysis!.Patterns!;
            var cell = grid.Cell(k / 16, voice);
            if (grid.NotesAt(k / 4, voice) != 0 || ((cell.Gates | cell.Noise) & (1 << (k & 15))) != 0) open++;
        }
        return open / 4.0;
    }
}
