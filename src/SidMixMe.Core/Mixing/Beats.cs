namespace SidMixMe.Mixing;

/// <summary>Beats of a clip, for snapping and for the lines in the timeline.</summary>
public static class Beats
{
    public const double MinBpm = 20, MaxBpm = 600;

    /// <summary>Source grid at a position. A manual downbeat stays in force up to the next anchor.</summary>
    internal static (double Origin, double? Bpm, double Until) Grid(Clip clip, double source)
    {
        if (clip.GridAnchors is not { Length: > 0 } anchors)
            return (clip.FirstBeat, clip.Bpm, double.PositiveInfinity);
        int lo = 0, hi = anchors.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (anchors[mid].At <= source + 1e-9) lo = mid + 1;
            else hi = mid;
        }
        double end = lo < anchors.Length ? anchors[lo].At : double.PositiveInfinity;
        return lo == 0 ? (clip.FirstBeat, clip.Bpm, end) : (anchors[lo - 1].At, anchors[lo - 1].Bpm, end);
    }

    internal static double? Tempo(Clip clip, double arranged)
    {
        double source = clip.ToTune(arranged);
        double? bpm = Grid(clip, source).Bpm;
        if (!clip.GridByHand && clip.GridAnchors is not { Length: > 0 }
            && clip.Analysis?.Sections?.At(source) is { Stable: true, Bpm: double local }
            && (bpm is null || !Sid.TuneSections.SameTempo(bpm.Value, local))) return local;
        return bpm;
    }

    /// <summary>
    /// The beats between two arranged positions, counted from the tune's first; every
    /// fourth begins a bar. Behind a loop's jump they start anew.
    /// </summary>
    public static IEnumerable<(double At, long Number)> Lines(Clip clip, double from, double to)
    {
        for (double at = from; at <= to;)
        {
            double tune = clip.ToTune(at);
            var (origin, tempo, until) = Grid(clip, tune);
            // Cancel the identical source times first. Off a loop this keeps
            // downbeats exact regardless of the visible window's start.
            double offset = at - tune;
            double boundary = offset + until;
            if (clip.Loop is { } loop && at < loop.To + (loop.Times - 1) * (loop.To - loop.From))
            {
                double length = loop.To - loop.From;
                double jump = loop.To + Math.Max(0, Math.Floor((at - loop.To) / length + 1 + 1e-9)) * length;
                if (jump > at) boundary = Math.Min(boundary, jump);
            }
            if (tempo is not double bpm)
            {
                if (!double.IsFinite(boundary) || boundary <= at) yield break;
                at = boundary;
                continue;
            }
            double beat = 60 / bpm;
            double number = Math.Ceiling((tune - origin) / beat - 1e-6);
            double line = offset + (origin + number * beat);
            if (line >= boundary - 1e-6 && boundary > at)
            {
                at = boundary;
                continue;
            }
            if (line > to || !(line + beat / 2 > at))
                yield break;
            yield return (line, (long)number);
            at = Math.Min(boundary, line + beat / 2);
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
        double tune = clip.ToTune(arranged);
        var (origin, tempo, until) = Grid(clip, tune);
        if (tempo is not double bpm) return arranged;
        double beat = 60 / bpm;
        double snapped = origin + Math.Round((tune - origin) / beat) * beat;
        if (snapped > until || until - tune < Math.Abs(tune - snapped)) snapped = until;
        return Math.Max(0, (arranged - tune) + snapped);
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
