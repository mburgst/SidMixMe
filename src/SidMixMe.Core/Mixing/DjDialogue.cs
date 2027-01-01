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

    // Expose an actual half-bar or bar of the next pitched part, then close
    // it again. The original source keeps advancing under the fader.
    private static void Hint(Deck a, Deck b, DjTrial trial, int bars)
    {
        if (bars < 8 || trial.Texture == DjTexture.Layered) return;
        double beat = 0.25 / bars;
        int limit = (int)Math.Round(trial.Swap / beat) - 3;
        int voice = 0;
        Answer best = default;
        for (int v = 1; v <= b.Grid.Voices; v++)
        {
            int track = TrackIndex(v);
            if (v == b.Roles.Melody || v == b.Roles.Bass || track >= b.Clip.Tracks.Count ||
                b.Clip.Tracks[track] is not { Mute: false, Gain: > 0 } part) continue;
            for (int k = 4; k <= Math.Min(16, limit - 2); k += 2)
            {
                double from = k * beat;
                if (b.Mask(v, from, beat) == 0 || b.Notes(v, from) == 0) continue;
                int notes = 0, heard = 0;
                double fit = 0;
                for (int j = 0; j < 4 && k + j < limit; j++)
                {
                    double t = (k + j) * beat;
                    int pitch = b.Notes(v, t);
                    if (pitch != 0)
                    {
                        if (Compatibility(a, a.Roles.Bass, b, v, t) < -0.3 ||
                            Compatibility(b, v, b, b.Roles.Melody, t) < -0.5) break;
                        notes |= pitch;
                        heard++;
                        fit += b.Notes(b.Roles.Melody, t) == 0 ? 0.32 : 0.1;
                    }
                    if (j is not (1 or 3) || heard < 2 || BitOperations.PopCount((uint)notes) < 2) continue;
                    double to = t + beat;
                    if (!SpaceFor(part.Volume, b.At(from - beat * 0.2), b.At(to + beat))) continue;
                    double score = fit + (k % 4 == 0 ? 0.12 : 0) - 0.025 * k;
                    if (score > best.Fit) (voice, best) = (v, new(from, to, j == 3 ? 0.55 : 0.64, score));
                }
            }
        }
        if (voice == 0) return;
        new Phrase(b.From, b.At(1), DjSide.Entry).Pulse(b.Clip.Tracks[TrackIndex(voice)].Volume,
            best.From, best.To, best.Gain);
        trial.HintVoice = voice;
        trial.Score += 0.19;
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
