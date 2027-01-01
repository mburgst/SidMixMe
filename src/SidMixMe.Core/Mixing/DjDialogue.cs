using System.Numerics;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    // Match the preceding question to an answer in source time. Compare
    // contour (including contrary motion) independently of absolute key.
    internal static double MotifFit(ReadOnlySpan<int> question, ReadOnlySpan<int> answer,
        ReadOnlySpan<int> rhythm, ReadOnlySpan<int> reply)
    {
        int count = Math.Min(Math.Min(question.Length, answer.Length), Math.Min(rhythm.Length, reply.Length));
        int motion = 0, same = 0, reverse = 0, steps = 0, hits = 0, common = 0;
        static int Step(int from, int to)
        {
            if (from == 0 || to == 0) return 0;
            int delta = BitOperations.TrailingZeroCount((uint)to) - BitOperations.TrailingZeroCount((uint)from);
            return (delta + 18) % 12 - 6;
        }
        for (int i = 0; i < count; i++)
        {
            common += BitOperations.PopCount((uint)(rhythm[i] & reply[i]));
            hits += BitOperations.PopCount((uint)(rhythm[i] | reply[i]));
            if (i == 0) continue;
            int x = Step(question[i - 1], question[i]), y = Step(answer[i - 1], answer[i]);
            if (x != 0 || y != 0) steps++;
            if (x == 0 || y == 0) continue;
            if (Math.Sign(x) == Math.Sign(y)) same++; else reverse++;
            if (Math.Abs(Math.Abs(x) - Math.Abs(y)) <= 1) motion++;
        }
        if (count < 2 || steps == 0 || question[0] == 0 || answer[0] == 0) return 0;
        double cadence = answer[count - 1] == 0 || (question[count - 1] & answer[count - 1]) != 0 ? 0.1 : 0;
        return (0.36 * Math.Max(same, reverse) + 0.24 * motion) / steps +
            0.30 * common / Math.Max(1, hits) + cadence;
    }

    private static double Motif(Deck a, int voice, Deck b, int start, int length, double beat)
    {
        if (length < 2 || length > start || length > 8) return 0;
        Span<int> call = stackalloc int[length], answer = stackalloc int[length];
        Span<int> rhythm = stackalloc int[length], reply = stackalloc int[length];
        for (int k = 0; k < length; k++)
        {
            double at = (start + k) * beat, before = (start - length + k) * beat;
            call[k] = b.Notes(b.Roles.Melody, before);
            answer[k] = a.Notes(voice, at);
            rhythm[k] = b.Mask(b.Roles.Melody, before, beat);
            reply[k] = a.Mask(voice, at, beat);
        }
        return MotifFit(call, answer, rhythm, reply);
    }

    // Only write into the silent part of a DJ envelope. Check both edges
    // and all interior points so that a short stutter is never overwritten.
    private static bool SpaceFor(Curve curve, double first, double last)
    {
        if (first < 0 || first >= last || curve.At(first) > 0.01 || curve.At(last) > 0.01) return false;
        foreach (var p in curve.Points)
            if (p.At >= first - 1e-6 && p.At <= last + 1e-6) return false;
        return true;
    }

    // Score by the *fraction* of useful beats. A long preview has to earn
    // its space. Keep the oscillator running so an answer stays in phase.
    private static void Hint(Deck a, Deck b, DjTrial trial, int bars)
    {
        if (trial.SkipPickup || bars < 8 || trial.Texture == DjTexture.Layered) return;
        int n = 4 * bars, limit = (int)Math.Round(trial.Swap * n) - 2;
        double beat = 1.0 / n;
        var history = a.Clip.FadeIn?.Dj;
        var usage = history?.Usage ?? default;
        (int Voice, int Start, int Length, DjPickup Kind, int Follow) best = default;
        double merit = 0;
        for (int v = 1; v <= b.Grid.Voices; v++)
        {
            int track = TrackIndex(v);
            if (v == b.Roles.Melody || v == b.Roles.Bass || track >= b.Clip.Tracks.Count ||
                b.Clip.Tracks[track] is not { Mute: false, Gain: > 0 } part) continue;
            var curve = part.Volume;
            int open = 0;
            while (open < n && curve.At(b.At(open * beat)) < 0.3) open++;
            bool Fits(int i) => Compatibility(a, a.Roles.Bass, b, v, i * beat) >= -0.3 &&
                Compatibility(b, v, b, b.Roles.Melody, i * beat) >= -0.5;
            bool Attack(int i) => b.Mask(v, i * beat, beat) != 0 && b.Notes(v, i * beat) != 0;
            for (int k = 4; k <= Math.Min(16, limit - 2); k += 2)
            {
                if (!Attack(k)) continue;
                foreach (int length in new[] { 2, 4, 6, 8 })
                {
                    int end = k + length;
                    if (end > limit || end >= open || !SpaceFor(curve, b.At((k - 0.2) * beat),
                        b.At((end + 0.5) * beat))) break;
                    bool split = length == 6;
                    if (split && !Attack(k + 4)) continue;
                    int notes = 0, heard = 0, space = 0, played = split ? 4 : length;
                    bool clash = false;
                    for (int i = k; i < end; i++)
                    {
                        if (split && i - k is 2 or 3) continue;
                        int pitch = b.Notes(v, i * beat);
                        if (pitch == 0) continue;
                        if (!Fits(i)) { clash = true; break; }
                        notes |= pitch;
                        heard++;
                        if (b.Notes(b.Roles.Melody, i * beat) == 0) space++;
                    }
                    if (clash || heard * 4 < 3 * played || BitOperations.PopCount((uint)notes) < 2) continue;
                    // If the normal entry is distant, expose a whole responding
                    // figure within two bars. Do not retrigger a silent source.
                    int follow = 0;
                    if (open - end > 8)
                    {
                        for (int i = end + 2; i <= Math.Min(end + 8, limit - 4); i++)
                        {
                            if (!Attack(i) || !SpaceFor(curve, b.At((i - 0.2) * beat), b.At((i + 4.5) * beat))) continue;
                            int active = 0;
                            for (int j = i; j < i + 4; j++)
                            {
                                if (!Fits(j)) { active = 0; break; }
                                if (b.Notes(v, j * beat) != 0) active++;
                            }
                            if (active < 3) continue;
                            follow = i;
                            if (i % 4 == 0) break;
                        }
                        if (follow == 0 && Enumerable.Range(end, open - end).Any(Attack)) continue;
                    }
                    var kind = length switch { 2 => DjPickup.Half, 4 => DjPickup.Bar,
                        6 => DjPickup.Split, _ => DjPickup.TwoBars };
                    double score = 0.10 * heard / played + 0.11 * space / played +
                        (k % 4 == 0 ? 0.06 : 0) + (end % 4 == 0 || !Attack(end) ? 0.06 : 0) +
                        (follow > 0 || open - end <= 8 ? 0.1 : 0) +
                        0.035 * Math.Min(4, BitOperations.PopCount((uint)notes)) - 0.006 * k -
                        0.075 * usage.Count(kind) - (history?.Shape?.Pickup == kind ? 0.14 : 0);
                    if (score <= merit) continue;
                    merit = score;
                    best = (v, k, length, kind, follow);
                }
            }
        }
        if (best.Voice == 0) return;
        var entry = new Phrase(b.From, b.At(1), DjSide.Entry);
        var fader = b.Clip.Tracks[TrackIndex(best.Voice)].Volume;
        void Expose(int start, int count, double gain) =>
            entry.Pulse(fader, start * beat, (start + count) * beat, gain);
        if (best.Kind == DjPickup.Split)
        {
            Expose(best.Start, 2, 0.52);
            Expose(best.Start + 4, 2, 0.64);
        }
        else Expose(best.Start, best.Length, best.Length == 2 ? 0.64 : 0.55);
        if (best.Follow > 0) Expose(best.Follow, 4, 0.68);
        trial.HintVoice = best.Voice;
        trial.Pickup = best.Kind;
        trial.Score += merit * 0.55;
    }

    // At a tempo change, listen for a *sequence* of reliable drum beats.
    // The existing source loop continues. A combined oscillator is eligible
    // only with the low EQ closed and percussion in the measured pattern.
    private static double BridgeUntil(Deck a, Deck b, int drum, int bars, double swap)
    {
        int n = 4 * bars, start = (int)Math.Round(swap * n);
        double beat = 1.0 / n, end = swap;
        int steady = 0;
        for (int i = start; i + 4 < n && i < start + 16; i += 4)
        {
            int anchors = 0, hits = 0, extra = 0;
            for (int j = 0; j < 4; j++)
            {
                double at = (i + j) * beat;
                int next = b.Mask(b.Roles.Drums, at, beat) | b.Mask(b.Roles.Bass, at, beat);
                if ((next & 1) != 0) anchors++;
                int old = a.Mask(drum, at, beat, drum == a.Roles.Bass);
                if (old != 0) hits++;
                if ((old & ~next) != 0) extra++;
            }
            if (hits < 2 || extra == 0 && steady > 0) break;
            end = (i + 4) * beat;
            steady = anchors >= 3 ? steady + 1 : 0;
            if (steady == 2) break;
        }
        return end;
    }

    // Only interrupt on a genuine boundary, and return on a new attack.
    // Leave the opening hook and a dual-purpose percussion guide intact.
    private static bool CanYield(Deck a, int voice, Deck b, Answer r, double beat, DjTrial trial)
    {
        int v = b.Roles.Melody;
        if (v == b.Roles.Drums || voice == a.Roles.Bass || voice == a.Roles.Drums ||
            r.Gain * a.Clip.Tracks[TrackIndex(voice)].Gain < 0.4 ||
            r.To - r.From < 1.99 * beat || r.To - r.From > 4.01 * beat ||
            trial.Landmark is double hook && r.From < hook + 4 * beat && r.To > hook) return false;
        int prev = b.Notes(v, r.From - beat * 0.5), here = b.Notes(v, r.From);
        bool boundary = prev == 0 || here == 0 ||
            prev != here && (b.Mask(v, r.From, beat) & 1) != 0;
        if (!boundary || b.Mask(v, r.To, beat) == 0 || a.Mask(voice, r.From, beat) == 0) return false;
        int pitched = 0, active = 0;
        for (double t = r.From; t < r.To - beat / 2; t += beat)
        {
            if (a.Notes(voice, t) != 0) pitched++;
            if (b.Notes(v, t) != 0) active++;
        }
        return active > 0 && pitched * beat >= (r.To - r.From) * 0.74;
    }

    // Score the completed envelopes. A brief pickup cannot by itself
    // establish the incoming ensemble. Count consecutive beats on the
    // same outgoing voice rather than scattered, nearly silent gates.
    private static double Continuity(Deck a, Deck b, int bars, DjTrial trial)
    {
        if (bars < 8) return 0;
        int n = bars * 4, change = (int)Math.Round(trial.Swap * n);
        int run = 0, established = n, response = 0, pulse = 0;
        Span<int> replies = stackalloc int[a.Grid.Voices];
        replies.Clear();
        for (int i = 0; i < n; i++)
        {
            double at = (i + 0.5) / n;
            bool Heard(Deck d, int v)
            {
                int track = TrackIndex(v);
                return track < d.Clip.Tracks.Count && d.Clip.Tracks[track] is { Mute: false } part &&
                    part.Gain * d.Gain(v, at) >= 0.30;
            }
            int parts = 0;
            for (int v = 1; v <= b.Grid.Voices; v++)
                if (Heard(b, v) && (b.Notes(v, at) != 0 || b.Attacks(v, at) != 0)) parts++;
            run = parts >= 2 ? run + 1 : 0;
            if (run == 8) established = Math.Min(i - 7, established);
            if (i < change || i >= change + 12) continue;
            for (int v = 1; v <= a.Grid.Voices; v++)
            {
                if (!Heard(a, v)) { replies[v - 1] = 0; continue; }
                if (v == a.Roles.Bass || v == a.Roles.Drums)
                {
                    if (v == a.Roles.Drums && a.Mask(v, (double)i / n, 1.0 / n, v == a.Roles.Bass) != 0) pulse++;
                    continue;
                }
                replies[v - 1] = a.Notes(v, at) == 0 ? 0 : replies[v - 1] + 1;
                if (i - replies[v - 1] + 1 <= change + 8) response = Math.Max(response, replies[v - 1]);
            }
        }
        double score = Math.Min(4, response) * 0.055 - 0.016 * Math.Clamp(established - 12, 0, 24);
        if (trial.WideTempo) score += Math.Min(8, pulse) * 0.045 - 2 * Math.Max(0, 0.5 - trial.Swap);
        return score;
    }

    // Preserve the upper part of a combined bass/snare only while its low
    // band is closed. Give the incoming kit first claim on coincident hits.
    private static void CarryRhythm(Deck a, Deck b, DjTrial trial, int drum, int bars, bool free)
    {
        bool combined = drum == a.Roles.Bass;
        if (combined && !free || bars < 8 || trial.Texture is DjTexture.Cycle or DjTexture.Pulse ||
            trial.Style == Break) return;
        double beat = 0.25 / bars;
        var curve = a.Clip.Tracks[TrackIndex(drum)].Volume;
        var exit = new Phrase(a.From, a.At(1), DjSide.Exit);
        int kept = 0, stable = 0;
        for (int i = (int)Math.Round(trial.Swap / beat); i < bars * 4 - 2; i++)
        {
            double t = i * beat;
            int old = a.Mask(drum, t, beat, combined);
            int next = b.Gain(b.Roles.Drums, t) >= 0.4 ? b.Mask(b.Roles.Drums, t, beat) : 0;
            if (next != 0) stable++; else stable = 0;
            if (stable >= 8 && kept >= 2 || kept >= 12) break;
            if (old == 0 || !SpaceFor(curve, a.At(t - beat * 0.15), a.At(t + beat * 0.95))) continue;
            int extra = old & ~next;
            if (extra == 0 || !combined && Compatibility(a, drum, b, b.Roles.Melody, t) < -0.3) continue;
            // Cut the gate around shared onsets rather than doubling the kick.
            int first = BitOperations.TrailingZeroCount((uint)extra);
            int last = first + 1;
            while (last < 4 && (next & (1 << last)) == 0) last++;
            double gain = (next == 0 ? 0.54 : 0.36) * (1 - 0.032 * kept);
            exit.Pulse(curve, t + first * beat / 4, t + Math.Min(0.90, last / 4.0) * beat, gain);
            kept++;
        }
        if (kept > 0) trial.Score += Math.Min(0.18, 0.035 * kept);
    }

    // Quiet replies between the accents of an outgoing upper voice. Recheck
    // the actual spectral balance of these points in the audio finalists.
    private static void Undercurrent(Deck a, Deck b, int drum, int bars, DjTrial trial)
    {
        if (bars < 8 || trial.Texture == DjTexture.Layered) return;
        int n = 4 * bars, guide = b.Roles.Melody, voice = 0;
        double beat = 1.0 / n, best = 0;
        int start = (int)Math.Round(n * trial.Swap) + 2;
        for (int v = 1; v <= a.Grid.Voices; v++)
        {
            int track = TrackIndex(v);
            if (v == a.Roles.Bass || v == drum || track >= a.Clip.Tracks.Count ||
                a.Clip.Tracks[track] is not { Mute: false, Gain: > 0 } part) continue;
            double fit = 0;
            for (int i = start; i < n - 2; i++)
            {
                double t = i * beat;
                if (a.Notes(v, t) == 0 || part.Volume.At(a.At(t)) > 0.05) continue;
                fit += 0.25 + Compatibility(a, v, b, guide, t);
            }
            if (fit > best) (voice, best) = (v, fit);
        }
        if (voice == 0) return;
        int index = TrackIndex(voice);
        var curve = a.Clip.Tracks[index].Volume;
        var exit = new Phrase(a.From, a.At(1), DjSide.Exit);
        int count = 0;
        for (int i = start; i < n - 3 && count < 3; i++)
        {
            double from = i * beat;
            if (a.Mask(voice, from, beat) == 0) continue;
            int k = i;
            while (k < Math.Min(n - 2, i + 4))
            {
                double at = k * beat;
                if (a.Notes(voice, at) == 0 || Compatibility(a, voice, b, guide, at) < -0.2 ||
                    Compatibility(a, voice, b, b.Roles.Bass, at) < -0.3 ||
                    !SpaceFor(curve, a.At(from - 0.2 * beat), a.At(at + beat))) break;
                k++;
            }
            if (k - i < 2) continue;
            double to = k * beat, middle = (from + to) / 2;
            double gain = b.Notes(guide, middle) == 0 ? 0.39 :
                (a.Attacks(voice, middle) & b.Attacks(guide, middle)) != 0 ? 0.22 : 0.31;
            exit.Line(curve, (from - 0.10 * beat, 0), (from, gain * 0.65),
                (middle, gain), (to - 0.25 * beat, gain * 0.48), (to, 0));
            (trial.Backing ??= []).Add((index, from, to));
            count++;
            i = k + 1;
        }
    }
}
