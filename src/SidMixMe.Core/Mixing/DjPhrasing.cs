using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    // Keep the new tune recognisable before bringing in the accompaniment.
    // Wait for the end of the opening figure, or for a real rest in it.
    private static double Accompaniment(Deck b, int bars, DjTrial trial, double hand)
    {
        if (trial.Texture == DjTexture.Layered) return hand;
        int n = bars * 4, voice = b.Roles.Melody;
        int last = (int)Math.Round(trial.Swap * n);
        int target = Math.Min(last, bars >= 12 ? 16 : 8);
        if (trial.Texture == DjTexture.Space) target = last;
        if (trial.Landmark is double hook && hook > 0)
            target = Math.Min(last, Math.Max(target, (int)Math.Round(hook * n) + 4));
        int low = Math.Min(last, Math.Max(4, target - 4));
        int best = target;
        double merit = double.NegativeInfinity;
        for (int i = low; i <= last; i++)
        {
            double at = (double)i / n;
            double rest = b.Notes(voice, at - 0.5 / n) == 0 ? 0.38 : 0;
            double score = rest + (i % 8 == 0 ? 0.34 : i % 4 == 0 ? 0.16 : 0)
                + (b.Part(at) != b.Part(at - 1.0 / n) ? 0.32 : 0) - 0.09 * Math.Abs(i - target);
            if (score > merit) (merit, best) = (score, i);
        }
        return (double)best / n;
    }

    // One return at the loop's original phase, after at least a bar of
    // absence. Keep the low band shut on a combined kick / bass oscillator.
    private static Answer? CycleAnswer(Deck a, Deck b, int drum, int bars, double release, bool shortened)
    {
        if (a.Clip.Tracks[TrackIndex(drum)].Loop is not { Dj: true } loop) return null;
        double bar = 1.0 / bars;
        double cycle = (loop.To - loop.From) / a.Span;
        if (cycle <= 0) return null;
        double length = shortened ? Math.Min(cycle / 2, bar / 2) : cycle;
        Answer? answer = null;
        for (double t = (loop.To - a.From) / a.Span; t + length <= 1 - bar / 2 + 1e-6; t += cycle)
        {
            if (t < release + bar - 1e-6 || a.At(t + length) > loop.Until + 1e-6) continue;
            double score = 0;
            for (double k = t; k < t + length - 1e-6; k += bar / 4)
            {
                int hits = a.Mask(drum, k, bar / 4, drum == a.Roles.Bass);
                if (hits == 0) continue;
                int occupied = b.Mask(b.Roles.Drums, k, bar / 4);
                score += (hits & ~occupied) != 0 ? 1 : 0.18;
                if (b.Notes(b.Roles.Melody, k) == 0) score += 0.4;
            }
            if (score > (answer?.Fit ?? 0)) answer = new(t, t + length, shortened ? 0.55 : 0.68, score);
        }
        return answer;
    }

    // A replacement is a different arrangement from filling an existing
    // hole. Test the old bass against every remaining pitched voice. The
    // exchange switches both oscillator faders and both low EQs together.
    private static BassReturn? Replacement(Deck a, Deck b, int bars, int change, VoiceLoop loop)
    {
        double beat = 0.25 / bars;
        double cycle = (loop.To - loop.From) / a.Span;
        int bass = a.Roles.Bass, incoming = b.Roles.Bass;
        if (cycle <= 0 || Math.Abs(a.Clip.Semitones - b.Clip.Semitones -
            Math.Round(a.Clip.Semitones - b.Clip.Semitones)) > 0.1) return null;
        BassReturn? best = null;
        double merit = 0;
        int swap = 4 * change;
        var history = a.Clip.FadeIn?.Dj?.Usage ?? default;
        for (int i = swap + 4; i <= bars * 4 - 6; i++)
        foreach (int length in new[] { 4, 2, 8 })
        {
            // Leave room for the first filtered snare bar and its release
            // before a shared oscillator can switch back to full bass.
            if (i + length > bars * 4 - 4 || i == swap + 4 &&
                (bass == a.Roles.Drums || a.Roles.Drums == a.Roles.Melody) &&
                a.Mask(bass, swap * beat, beat, true) != 0) continue;
            double t = i * beat, stop = (i + length) * beat;
            double phase = (t - (loop.From - a.From) / a.Span) / cycle;
            if (phase < 0.99 || Math.Abs(phase - Math.Round(phase)) > 0.02 ||
                a.At(stop) > loop.Until + 1e-6 || b.Part(t) == DjPart.Refrain) continue;
            int heard = 0, pitched = 0, movement = 0, fills = 0;
            double fit = 0;
            bool clash = false;
            for (int k = 0; k < length; k++)
            {
                double at = t + (k + 0.5) * beat;
                if (b.Part(at) == DjPart.Refrain) { clash = true; break; }
                if (k > 0 && a.Notes(bass, at) != a.Notes(bass, at - beat)) movement++;
                if ((a.Mask(bass, t + k * beat, beat, true) &
                    ~b.Mask(b.Roles.Drums, t + k * beat, beat)) != 0) fills++;
                if (a.Notes(bass, at) == 0) continue;
                heard++;
                for (int v = 1; v <= b.Grid.Voices; v++)
                {
                    if (v == incoming || TrackIndex(v) >= b.Clip.Tracks.Count ||
                        b.Clip.Tracks[TrackIndex(v)].Mute || b.Notes(v, at) == 0) continue;
                    double harmony = Compatibility(a, bass, b, v, at);
                    if (harmony < -0.3) clash = true;
                    fit += harmony;
                    pitched++;
                }
            }
            // Avoid losing a combined kick at either boundary.
            if (clash || heard < Math.Max(2, length / 2) || pitched < 1 || fit / pitched < 0.35 ||
                a.Mask(bass, t, beat) == 0 || b.Mask(incoming, stop, beat) == 0 ||
                incoming == b.Roles.Drums && a.Mask(bass, t, beat, true) == 0) continue;
            bool boundary = b.Part(stop) != b.Part(stop - beat) ||
                b.Notes(incoming, stop - beat) != b.Notes(incoming, stop);
            double score = fit / pitched + 0.22 * fills / length +
                (boundary ? 0.15 : 0) + ((b.Mask(incoming, stop, beat) & 1) != 0 ? 0.12 : 0) +
                (i % 4 == 0 ? 0.08 : 0) + (length == 4 ? 0.07 : length == 8 && movement >= 4 ? 0.14 : 0) -
                (history.Used(i - swap, length) ? 0.35 : 0);
            if (score > merit) (merit, best) = (score, new(t, stop));
        }
        return best;
    }

    // Estimate interference from register, pitch, attacks and actual faders,
    // not from a fixed maximum number of voices. Give the new lead a clear
    // first phrase and let the outgoing deck leave a real gap after the swap.
    private static double Arrangement(Deck a, Deck b, DjTrial trial, int bars)
    {
        int n = 4 * bars, guide = b.Roles.Melody;
        int last = 0, runs = 0, occupied = 0, lead = 0, late = 0, motion = 0;
        double overlap = 0;
        Deck[] decks = [a, b];
        for (int i = 0; i < n; i++)
        {
            double t = (i + 0.5) / n;
            int notes = b.Notes(guide, t);
            double gain = b.Gain(guide, t);
            bool playing = notes != 0 && gain >= 0.3;
            if (playing)
            {
                lead++;
                if (t >= 0.75) late++;
                if (notes != last) motion++;
            }
            last = notes;
            bool old = false;
            foreach (var deck in decks)
            for (int v = 1; v <= deck.Grid.Voices; v++)
            {
                if (TrackIndex(v) >= deck.Clip.Tracks.Count || deck.Clip == b.Clip && v == guide) continue;
                var track = deck.Clip.Tracks[TrackIndex(v)];
                if (track.Mute || track.Gain <= 0) continue;
                double level = deck.Gain(v, t) * track.Gain;
                if (level < 0.16) continue;
                bool pitched = deck.Notes(v, t) != 0;
                if (deck.Clip == a.Clip && (pitched || deck.Mask(v, (double)i / n, 1.0 / n) != 0)) old = true;
                if (!playing || !pitched) continue;
                double distance = Math.Abs(deck.Cell(v, t).Height + deck.Clip.Semitones -
                    b.Cell(guide, t).Height - b.Clip.Semitones);
                double near = Math.Max(0, 1 - distance / 16);
                double clash = Math.Max(0, 0.5 - Compatibility(deck, v, b, guide, t));
                double coincident = (deck.Attacks(v, t) & b.Attacks(guide, t)) != 0 ? 0.2 : 0;
                overlap += level * gain * (near * (0.25 + coincident) + 0.45 * clash);
            }
            if (t < trial.Swap) continue;
            if (old) { occupied++; runs++; } else runs = 0;
            if (runs > 8) overlap += 0.6;
        }
        double after = (1 - trial.Swap) * n;
        double cost = overlap / n + 0.7 * Math.Max(0, occupied / after - 0.56);
        if (lead < n / 4) cost += 0.22;
        if (late == 0) cost += 0.12;
        if (bars >= 8 && motion >= 4 && late > 0) cost -= 0.12;
        return cost;
    }
}
