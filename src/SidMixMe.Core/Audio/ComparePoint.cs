using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Bar clock for a transition. The UI projects downbeats through the
/// actual tempo map once. The producer uses binary searches and never allocates.</summary>
internal readonly record struct ComparePoint(long Entry, double BeatFrames)
{
    private readonly double[]? _bars;
    private readonly double _tail;

    private ComparePoint(long entry, double beat, double tail, double[] bars) : this(entry, beat)
        => (_tail, _bars) = (tail, bars);

    public static ComparePoint For(Clip incoming, double? until = null)
    {
        var time = new TimeMap(incoming.Speed, incoming.Tempo);
        double Beat(double at) => 60 * Player.SampleRate / ((Beats.Tempo(incoming, at) ?? 0) * time.TempoAt(at));
        double beat = Beat(incoming.In);
        long entry = (long)(incoming.Start * Player.SampleRate);
        if (!double.IsFinite(beat) || beat <= 0) return new(entry, 0);
        if (until == null) return new(entry, beat);
        double start = time.ToHeard(incoming.In);
        // Keep one following downbeat to interpolate the last partial bar.
        double end = Math.Min(incoming.Out, time.ToArranged(start + until.Value - incoming.Start) + 12);
        double[] bars = [.. Beats.Lines(incoming, incoming.In, end)
            .Where(p => p.Number % 4 == 0)
            .Select(p => (incoming.Start + time.ToHeard(p.At) - start) * Player.SampleRate)];
        double tail = Beat(end);
        return new(entry, beat, double.IsFinite(tail) && tail > 0 ? tail : beat, bars);
    }

    private double Phase(double frame)
    {
        if (_bars is not { Length: > 0 } marks) return (frame - Entry) / (4 * BeatFrames);
        if (frame <= marks[0]) return (frame - marks[0]) / (4 * BeatFrames);
        if (frame >= marks[^1]) return marks.Length - 1 + (frame - marks[^1]) / (4 * _tail);
        int i = Array.BinarySearch(marks, frame);
        if (i >= 0) return i;
        i = ~i;
        return i - 1 + (frame - marks[i - 1]) / (marks[i] - marks[i - 1]);
    }

    private double Frame(double phase)
    {
        if (_bars is not { Length: > 0 } marks) return Entry + phase * 4 * BeatFrames;
        if (phase <= 0) return marks[0] + phase * 4 * BeatFrames;
        if (phase >= marks.Length - 1) return marks[^1] + (phase - (marks.Length - 1)) * 4 * _tail;
        int i = (int)phase;
        return double.Lerp(marks[i], marks[i + 1], phase - i);
    }

    /// <summary>Distance to the nth upcoming downbeat. A short loop can carry
    /// the clock across many wraps. A range containing no downbeat keeps time
    /// at the entry tempo. A boundary belongs to its nearest PCM frame.</summary>
    internal long FramesUntil(long at, PlaybackLoop range, int bars)
    {
        long first = (long)Math.Ceiling(Phase(range.Start - 0.5));
        long limit = (long)Math.Ceiling(Phase(range.End - 0.5));
        long count = limit - first;
        if (count <= 0) return Math.Max(1L, (long)Math.Round(4 * bars * BeatFrames));
        long wanted = (long)Math.Ceiling(Phase(at + 0.5)) + bars - 1;
        long loops = (wanted - first) / count;
        double frame = Frame(wanted - loops * count);
        return Math.Max(1, (long)Math.Floor(frame + 0.5) + loops * (range.End - range.Start) - at);
    }

    public long Map(long at, PlaybackLoop a, ComparePoint b, PlaybackLoop target)
    {
        long size = target.End - target.Start;
        if (BeatFrames > 0 && b.BeatFrames > 0)
        {
            double phase = Phase(at);
            // Preserve a bar boundary even if rounding the two tempo maps
            // independently would put it one sample either side of the beat.
            if (Math.Abs(Frame(Math.Round(phase)) - at) <= 0.5) phase = Math.Round(phase);
            double first = b.Phase(target.Start - 0.5), end = b.Phase(target.End - 0.5);
            if (phase < first) phase += Math.Ceiling(first - phase);
            if (phase >= end) phase -= Math.Floor(phase - end) + 1;
            if (phase >= first && phase < end)
                return Math.Clamp((long)Math.Floor(b.Frame(phase) + 0.5), target.Start, target.End - 1);
        }
        return target.Start + (long)((double)(at - a.Start) / (a.End - a.Start) * size);
    }
}
