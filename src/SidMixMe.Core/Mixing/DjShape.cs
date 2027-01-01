namespace SidMixMe.Mixing;

// Keep only two handovers, including across a project save and reopen.
// The compact description steers future choices independently of playback.
internal readonly record struct DjShape(string? Break, int Beats, double Swap, int First,
    bool Hint, bool Return, double Carry, double Contrast)
{
    internal double Repetition(DjDecision? previous)
    {
        if (previous == null) return 0;
        double cost = previous.Shape is { } recent ? Similarity(recent) :
            Break != null && previous.BreakKind == Break && previous.BreakBeats == Beats ? 0.6 : 0;
        if (previous.Earlier is { } earlier) cost += 0.48 * Similarity(earlier);
        return cost;
    }

    private double Similarity(DjShape prior)
    {
        double cost = 0;
        if (Break != null && Break == prior.Break) cost += Beats == prior.Beats ? 0.76 : 0.25;
        if (Math.Abs(Swap - prior.Swap) < 0.08) cost += 0.15;
        if (First == prior.First && Hint == prior.Hint) cost += 0.10;
        if (Return && prior.Return) cost += 0.25;
        if (Math.Abs(Carry - prior.Carry) < 0.1) cost += 0.13;
        if (Math.Abs(Contrast - prior.Contrast) < 0.12) cost += 0.11;
        return cost;
    }
}

internal static partial class DjMix
{
    private static DjShape ShapeOf(Deck a, Deck b, DjTrial trial, int bars)
    {
        int n = 4 * bars, carry = 0;
        double before = 0, after = 0;
        int change = (int)Math.Round(trial.Swap * n);
        for (int i = Math.Max(0, change - 4); i < n; i++)
        {
            double at = (i + 0.5) / n;
            double Energy(Deck d)
            {
                double sum = 0;
                for (int v = 1; v <= d.Grid.Voices; v++)
                {
                    int track = TrackIndex(v);
                    if (track >= d.Clip.Tracks.Count || d.Clip.Tracks[track].Mute ||
                        d.Notes(v, at) == 0 && d.Attacks(v, at) == 0) continue;
                    double level = d.Gain(v, at) * d.Clip.Tracks[track].Gain;
                    sum += level * level;
                }
                return sum;
            }
            double old = Energy(a);
            if (i >= change && old >= 0.02) carry++;
            if (i < change) before += old + Energy(b);
            else if (i < change + 4) after += old + Energy(b);
        }
        return new(trial.BreakKind, trial.BreakBeats, trial.Swap, trial.Guide,
            trial.HintVoice > 0, trial.Trade, (double)carry / Math.Max(1, n - change),
            (after - before) / (before + after + 1e-6));
    }
}
