namespace SidMixMe.Mixing;

/// <summary>Beats of a clip, for snapping and for the lines in the timeline.</summary>
public static class Beats
{
    public const double MinBpm = 20, MaxBpm = 600;

    /// <summary>
    /// The beats between two arranged positions, counted from the tune's first; every
    /// fourth begins a bar. Behind a loop's jump they start anew.
    /// </summary>
    public static IEnumerable<(double At, long Number)> Lines(Clip clip, double from, double to)
    {
        if (clip.Bpm is not double bpm)
            yield break;
        double beat = 60 / bpm;
        for (double at = from; at <= to;)
        {
            double tune = clip.ToTune(at);
            double number = Math.Ceiling((tune - clip.FirstBeat) / beat - 1e-6);
            double line = at + clip.FirstBeat + number * beat - tune;
            if (clip.Loop is { } loop && at < loop.To + (loop.Times - 1) * (loop.To - loop.From))
            {
                double length = loop.To - loop.From;
                double jump = loop.To + Math.Max(0, Math.Floor((at - loop.To) / length + 1 + 1e-9)) * length;
                if (line > jump - 1e-6 && jump > at)
                {
                    at = jump;
                    continue;
                }
            }
            if (line > to || !(line + beat / 2 > at))
                yield break;
            yield return (line, (long)number);
            at = line + beat / 2;
        }
    }

    /// <summary>Double and half time fit as well: the factor nearest to 1 that keeps the beat.</summary>
    public static double Fold(double speed)
    {
        if (!(speed > 0) || !double.IsFinite(speed))
            throw new ArgumentOutOfRangeException(nameof(speed));
        while (speed > Math.Sqrt(2)) speed /= 2;
        while (speed < Math.Sqrt(0.5)) speed *= 2;
        return speed;
    }

    /// <summary>The beat nearest to an arranged position, or the position itself without a known tempo.</summary>
    public static double Snap(Clip clip, double arranged)
    {
        if (clip.Bpm is not double bpm)
            return arranged;
        double beat = 60 / bpm, tune = clip.ToTune(arranged);
        double snapped = clip.FirstBeat + Math.Round((tune - clip.FirstBeat) / beat) * beat;
        return Math.Max(0, arranged + snapped - tune);
    }

    /// <summary>
    /// The start nearest to the wanted one at which a clip's beats fall on those of
    /// another, judged where the two begin to sound together. Null when they never do.
    /// </summary>
    public static double? Align(Clip clip, double start, Clip other)
    {
        if (clip.Bpm is null || other.Bpm is not double otherBpm)
            return null;
        var time = new TimeMap(clip.Speed, clip.Tempo);
        var otherTime = new TimeMap(other.Speed, other.Tempo);
        double End(Clip c, TimeMap t, double from) => from + t.ToHeard(c.Out) - t.ToHeard(c.In);
        double together = Math.Max(start, other.Start);
        if (together >= Math.Min(End(clip, time, start), End(other, otherTime, other.Start)))
            return null;

        double Beat(Clip c, TimeMap t, double from, double at) =>
            from + t.ToHeard(Snap(c, t.ToArranged(at - from + t.ToHeard(c.In)))) - t.ToHeard(c.In);
        double own = Beat(clip, time, start, together);
        double target = Beat(other, otherTime, other.Start, own);
        double shift = target - own, period = 60 / otherBpm / otherTime.TempoAt(other.In);
        return Math.Abs(shift) <= period ? start + shift : null;
    }
}
