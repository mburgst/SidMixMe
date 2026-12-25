using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Beats of a clip, for snapping and for the lines in the timeline.</summary>
internal static class Beats
{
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
