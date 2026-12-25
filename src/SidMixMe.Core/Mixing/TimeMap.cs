namespace SidMixMe.Mixing;

/// <summary>
/// Turns arranged time into heard time and back, exactly, for a tempo that changes in
/// straight lines. Heard time starts at 0 where the arranged time does.
/// </summary>
public sealed class TimeMap
{
    public const double MinTempo = 0.25, MaxTempo = 4;

    private readonly record struct Segment(double Arranged, double Heard, double Tempo, double Slope);
    private readonly Segment[] _segments;

    public TimeMap(double speed, Curve tempo)
    {
        double Limit(double value) => Math.Clamp(value * speed, MinTempo, MaxTempo);

        List<CurvePoint> points = [.. tempo.Points.Where(p => p.At > 0)];
        var segments = new List<Segment>();
        double at = 0, heard = 0, value = Limit(tempo.At(0));
        foreach (CurvePoint point in points)
        {
            double length = point.At - at, next = Limit(point.Value);
            if (length < 1e-9)
            {
                value = next;
                continue;
            }
            var segment = new Segment(at, heard, value, tempo.Points[0].At >= point.At ? 0 : (next - value) / length);
            segments.Add(segment);
            heard = ToHeard(segment, point.At);
            (at, value) = (point.At, next);
        }
        segments.Add(new Segment(at, heard, value, 0));
        _segments = [.. segments];
    }

    public double TempoAt(double arranged)
    {
        Segment s = Find(arranged, heard: false);
        return s.Tempo + s.Slope * (arranged - s.Arranged);
    }

    public double ToHeard(double arranged) => ToHeard(Find(arranged, heard: false), arranged);

    public double ToArranged(double heard)
    {
        Segment s = Find(heard, heard: true);
        double time = heard - s.Heard;
        return s.Arranged + (Math.Abs(s.Slope) < 1e-9 ? time * s.Tempo : s.Tempo * Math.Exp(s.Slope * time) / s.Slope - s.Tempo / s.Slope);
    }

    private static double ToHeard(Segment s, double arranged)
    {
        double length = arranged - s.Arranged;
        return s.Heard + (Math.Abs(s.Slope) < 1e-9 ? length / s.Tempo : Math.Log(1 + s.Slope * length / s.Tempo) / s.Slope);
    }

    private Segment Find(double value, bool heard)
    {
        int i = _segments.Length - 1;
        while (i > 0 && (heard ? _segments[i].Heard : _segments[i].Arranged) > value)
            i--;
        return _segments[i];
    }
}
