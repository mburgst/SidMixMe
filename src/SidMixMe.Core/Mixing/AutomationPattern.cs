using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

internal enum PatternLane { Volume, Bass, Mid, Treble, Filter, Tempo, Voices }

/// <summary>One edge per beat in arranged time, before the speed curve is applied.
/// A pattern uses fractions of the beat count, never absolute playback seconds.</summary>
internal sealed class BeatSpan
{
    private readonly double[] _edges;
    public double Start => _edges[0];
    public double End => _edges[^1];
    public int Count => _edges.Length - 1;
    private BeatSpan(double[] edges) => _edges = edges;

    internal BeatSpan? MapTo(Clip clip, Clip other)
    {
        var a = new TimeMap(clip.Speed, clip.Tempo);
        var b = new TimeMap(other.Speed, other.Tempo);
        double delta = clip.Start - a.ToHeard(clip.In) - other.Start + b.ToHeard(other.In);
        double[] edges = [.. _edges.Select(t => b.ToArranged(delta + a.ToHeard(t)))];
        if (edges[0] < other.In - 1e-6 || edges[^1] > other.Out + 1e-6 ||
            delta + a.ToHeard(Start) < b.ToHeard(other.In) - 1e-6) return null;
        return new(edges);
    }

    public static BeatSpan? From(Clip clip, double position, int count)
    {
        if (count is < 1 or > 128) return null;
        double start = Math.Max(clip.In, Beats.Snap(clip, position));
        double[] edges = [.. Beats.Lines(clip, start, clip.Out + 1e-6).Take(count + 1)
            .Select(b => Math.Clamp(b.At, clip.In, clip.Out))];
        if (edges.Length != count + 1) return null;
        for (int i = 1; i < edges.Length; i++)
            if (edges[i] - edges[i - 1] < 0.001) return null;
        return new(edges);
    }

    public double At(double fraction)
    {
        double beat = Math.Clamp(fraction, 0, 1) * Count;
        int i = Math.Min(Count - 1, (int)beat);
        return _edges[i] + (beat - i) * (_edges[i + 1] - _edges[i]);
    }

    public double Fraction(double at)
    {
        int i = Array.BinarySearch(_edges, at);
        if (i >= 0) return (double)i / Count;
        i = Math.Clamp(~i - 1, 0, Count - 1);
        return (i + (at - _edges[i]) / (_edges[i + 1] - _edges[i])) / Count;
    }
}

internal sealed partial record AutomationPattern(string Name, PatternLane Lane, int Beats, CurvePoint[][] Lines)
{
    public static readonly AutomationPattern[] BuiltIns =
    [
        new("Bass Kill", PatternLane.Bass, 16, [[new(0, 1), new(1, 0)]]),
        new("Filter Build-up", PatternLane.Filter, 32, [[new(0, -0.92), new(1, 0)]]),
        new("Breakdown", PatternLane.Voices, 16,
            [.. Enumerable.Range(0, 3).Select(i => new CurvePoint[] {
                new(0, 1), new((1 + i * 5) / 16d, 1), new((5 + i * 5) / 16d, 0), new(1, 0) })]),
        new("Stutter", PatternLane.Volume, 4,
            [[.. Enumerable.Range(0, 8).SelectMany(i => new CurvePoint[] {
                new(i / 8d, 1), new((i + 0.45) / 8, 1), new((i + 0.5) / 8, 0), new((i + 0.95) / 8, 0) }), new(1, 1)]]),
        new("Slow Down", PatternLane.Tempo, 16, [[new(0, 1), new(1, 0.75)]])
    ];

    [JsonIgnore]
    public bool Valid
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name) || Name.Length > 48 || !Enum.IsDefined(Lane) ||
                Beats is < 1 or > 128 || Lines is null || Lines.Length != (Lane == PatternLane.Voices ? 3 : 1)) return false;
            foreach (var line in Lines)
            {
                if (line is not { Length: >= 2 and <= 4096 } || line[0]?.At != 0 || line[^1]?.At != 1) return false;
                double last = -1;
                foreach (var p in line)
                {
                    if (p is null || !(p.At > last && p.At <= 1) || !double.IsFinite(p.Value) ||
                        !(Lane switch
                        {
                            PatternLane.Filter => p.Value is >= -1 and <= 1,
                            PatternLane.Tempo => p.Value is >= 0.5 and <= 2,
                            _ => p.Value is >= 0 and <= 2
                        })) return false;
                    last = p.At;
                }
            }
            return Enum.IsDefined(Effect) && (Effect == PatternEffect.Curves || Lane == PatternLane.Voices) &&
                (Extra is null || Extra.Length <= 6 &&
                Extra.All(p => p is { Extra: null, Valid: true } && p.Beats == Beats) &&
                Extra.Select(p => p.Lane).Append(Lane).Distinct().Count() == Extra.Length + 1);
        }
    }

    private static Curve[] Targets(Clip clip, PatternLane lane) => lane switch
    {
        PatternLane.Volume => [clip.Volume], PatternLane.Bass => [clip.Bass.Curve],
        PatternLane.Mid => [clip.Mid.Curve], PatternLane.Treble => [clip.Treble.Curve],
        PatternLane.Filter => [clip.FilterCurve], PatternLane.Tempo => [clip.Tempo],
        // The fourth track carries the residual, not an oscillator.
        PatternLane.Voices => [.. clip.Tracks.Where((_, i) => i % Clip.TracksPerChip != 3).Select(t => t.Volume)],
        _ => []
    };

    public static AutomationPattern? Capture(Clip clip, PatternLane lane, BeatSpan span, int chip = 0)
    {
        var curves = lane == PatternLane.Tempo ? [Blend.OwnTempo(clip)] : Targets(clip, lane);
        CurvePoint[] Read(Curve curve)
        {
            double neutral = lane == PatternLane.Filter ? 0 : 1;
            return [new(0, curve.At(span.Start, neutral)),
                .. curve.Points.Where(p => p.At > span.Start && p.At < span.End).DistinctBy(p => p.At)
                    .Select(p => p with { At = span.Fraction(p.At) }),
                new(1, curve.At(span.End, neutral))];
        }
        var result = new AutomationPattern("Clipboard", lane, span.Count,
            [.. curves.Skip(lane == PatternLane.Voices ? Math.Max(0, chip - 1) * 3 : 0).Take(3).Select(Read)]);
        return result.Valid ? result : null;
    }

    public string? Problem(Clip clip, BeatSpan span)
    {
        if (!Valid) return "This pattern is invalid.";
        if (clip.Tracks.Count < 3 && Parts.Any(p => p.Lane == PatternLane.Voices)) return "This tune needs three voices.";
        if (Lane != PatternLane.Tempo && Extra?.Any(p => p.Lane == PatternLane.Tempo) != true) return null;
        if (clip.ProtectTempo) return "Disable original tempo protection before applying a tempo curve.";
        if (new[] { clip.FadeIn, clip.FadeOut }.Any(f => f?.Tempo is { } g &&
            g.From <= span.End + 0.005 && g.To >= span.Start - 0.005))
            return "This overlaps a glide. Reset automatic tempo first or move the pattern.";
        return null;
    }

    public void Paste(Clip clip, BeatSpan span, bool reverse)
    {
        if (Problem(clip, span) is string message) throw new InvalidOperationException(message);
        Apply(clip, span, reverse, new(), false);
    }

    private static void Write(Curve curve, PatternLane lane, BeatSpan span, bool reverse, CurvePoint[] line,
        double strength, double left, double right)
    {
        double neutral = lane == PatternLane.Filter ? 0 : 1;
        var points = line.Select(point =>
        {
            double at = span.At(reverse ? 1 - point.At : point.At);
            return new CurvePoint(at, strength == 1 ? point.Value : double.Lerp(curve.At(at, neutral), point.Value, strength));
        }).OrderBy(p => p.At).ToArray();
        // Short ramps restore the previous curve on either side. Never erase
        // an adjacent edit, even one closer than the ramp length.
        double from = span.Start, to = span.End;
        double a = curve.At(left, neutral), b = curve.At(right, neutral);
        curve.Points.RemoveAll(p => p.At >= from && p.At <= to);
        if (left < from && !curve.Points.Exists(p => p.At >= left && p.At < from)) curve.Add(left, a);
        if (right > to && !curve.Points.Exists(p => p.At <= right && p.At > to)) curve.Add(right, b);
        foreach (var point in points) curve.Add(point.At, point.Value);
    }
}
