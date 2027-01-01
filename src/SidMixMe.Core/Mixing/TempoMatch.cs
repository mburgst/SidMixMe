namespace SidMixMe.Mixing;

// Map both decks to the outgoing grid. A double-time incoming track keeps
// its real tempo. Only the values used to compare the two grids are folded.
internal readonly record struct TempoBand(double Original, double Low, double High)
{
    internal static TempoBand Of(double bpm, (double Down, double Up) limits) =>
        new(bpm, bpm * Math.Max(TimeMap.MinTempo, 1 - limits.Down),
            bpm * Math.Min(TimeMap.MaxTempo, 1 + limits.Up));
}

internal readonly record struct TempoMatch(TempoBand Left, TempoBand Right, double Multiplier)
{
    internal double Low => Math.Max(Left.Low, Right.Low);
    internal double High => Math.Min(Left.High, Right.High);
    internal bool Shared => Low <= High + 1e-8;
    internal double Middle => Math.Sqrt(Left.Original * Right.Original);

    internal static TempoMatch? Between(Clip a, Clip b, int limit)
    {
        if (a.Bpm is not double x || b.Bpm is not double y) return null;
        double multiple = Math.Pow(2, Math.Round(Math.Log2(x / y)));
        return new(TempoBand.Of(x, a.TempoLimits(limit)), TempoBand.Of(y * multiple, b.TempoLimits(limit)), multiple);
    }

    // The overlap can use the same tempo when there is a shared interval.
    // Otherwise come as close as the limits permit on each side.
    internal (double Exit, double Entry) Speeds()
    {
        double centre = Shared ? Math.Clamp(Middle, Low, Math.Max(Low, High)) : (Low + High) * 0.5;
        return (Math.Clamp(centre, Left.Low, Left.High) / Left.Original,
            Math.Clamp(centre, Right.Low, Right.High) / Right.Original);
    }
}

public static partial class Blend
{
    // Approach the overlap, hold through the fade, then return to the
    // incoming track's base speed. Keep both ramps outside the opposite
    // handovers. Do not draw over an existing tempo edit.
    private static Glide? Stage(Clip c, double start, double end, double rate, bool exit)
    {
        if (c.ProtectTempo || c.SpeedByHand || c.Bpm is not double bpm) return null;
        double edge = exit ? start : end;
        double room = exit ? Math.Max(c.In, c.FadeIn?.Tempo?.To ?? c.FadeIn?.To ?? c.In)
            : Math.Min(c.Out, c.FadeOut?.Tempo?.From ?? c.FadeOut?.From ?? c.Out);
        double ramp = Math.Min(4 * 240 / bpm, Math.Abs(room - edge) - 0.01);
        if (ramp < 0.25 || (exit ? edge <= room : edge >= room)) return null;
        double from = exit ? edge - ramp : start;
        double to = exit ? end : edge + ramp;
        if (c.Tempo.Points.Any(p => p.At >= from - Near && p.At <= to + Near)) return null;
        double baseRate = c.Tempo.At(exit ? from : to);
        if (Math.Abs(baseRate - 1) > Near || Math.Abs(c.Speed - rate) < Near) return null;
        var undo = Cut(c.Tempo, from, to);
        if (exit)
        {
            c.Tempo.Add(from, baseRate);
            c.Tempo.Add(edge, rate / c.Speed);
            c.Tempo.Add(to, rate / c.Speed);
        }
        else
        {
            c.Tempo.Add(from, rate / c.Speed);
            c.Tempo.Add(edge, rate / c.Speed);
            c.Tempo.Add(to, baseRate);
        }
        return undo;
    }
}
