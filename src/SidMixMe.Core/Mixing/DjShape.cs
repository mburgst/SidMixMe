using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

internal enum DjPickup { None, Half, Bar, TwoBars, Split }

// A bounded summary of the whole set, plus the two detailed shapes below.
// Counts saturate so a very long playlist cannot drown out local evidence.
internal readonly record struct DjUsage(int Half, int Bar, int TwoBars, int Split, int Returns)
{
    internal int Count(DjPickup kind) => kind switch
    {
        DjPickup.Half => Half, DjPickup.Bar => Bar, DjPickup.TwoBars => TwoBars,
        DjPickup.Split => Split, _ => 0
    };

    private static int Slot(int delay, int beats) =>
        1 << (3 * Math.Clamp(delay / 2 - 2, 0, 9) + (beats <= 2 ? 0 : beats <= 4 ? 1 : 2));

    internal bool Used(int delay, int beats) => (Returns & Slot(delay, beats)) != 0;

    internal DjUsage Add(DjTrial trial)
    {
        var prior = this;
        int Next(DjPickup kind) => Math.Min(8, prior.Count(kind) + (trial.Pickup == kind ? 1 : 0));
        return new(Next(DjPickup.Half), Next(DjPickup.Bar), Next(DjPickup.TwoBars), Next(DjPickup.Split),
            trial.Trade ? Returns | Slot(trial.ReturnDelay, trial.ReturnBeats) : Returns);
    }
}

internal readonly record struct DjShape(string? Break, int Beats, double Swap, int First,
    bool Hint, bool Return, double Carry, double Contrast)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DjPickup Pickup { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ReturnDelay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ReturnBeats { get; init; }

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
        if (Hint && Pickup != DjPickup.None && Pickup == prior.Pickup) cost += 0.11;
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
            (after - before) / (before + after + 1e-6))
        {
            Pickup = trial.Pickup, ReturnDelay = trial.ReturnDelay, ReturnBeats = trial.ReturnBeats
        };
    }
}
