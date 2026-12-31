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
    private readonly int _last;
    private int _byHeard, _byArranged;

    public TimeMap(double speed, Curve tempo)
    {
        double Limit(double value) => Math.Clamp(value * speed, MinTempo, MaxTempo);

        double at = 0, heard = 0, value = Limit(tempo.At(0));
        // A flat tempo or a lone point needs just one segment.
        if (tempo.Points.Count < 2)
        {
            _segments = [new Segment(0, 0, value, 0)];
            return;
        }
        _segments = new Segment[tempo.Points.Count + 1];
        foreach (CurvePoint point in tempo.Points)
        {
            if (point.At <= 0)
                continue;
            double length = point.At - at, next = Limit(point.Value);
            if (length < 1e-9)
            {
                value = next;
                continue;
            }
            var segment = new Segment(at, heard, value, tempo.Points[0].At >= point.At ? 0 : (next - value) / length);
            _segments[_last++] = segment;
            heard = ToHeard(segment, point.At);
            (at, value) = (point.At, next);
        }
        _segments[_last] = new Segment(at, heard, value, 0);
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
        if (_last == 0) return _segments[0];
        ref int cursor = ref (heard ? ref _byHeard : ref _byArranged);
        int i = cursor;
        double At(int index) => heard ? _segments[index].Heard : _segments[index].Arranged;
        // Check the bracket even when UI and audio are reading the same map.
        if (At(i) <= value)
        {
            if (i == _last || At(i + 1) > value) return _segments[i];
            if (i + 1 == _last || At(i + 2) > value) return _segments[cursor = i + 1];
        }
        int lo = 0, hi = _last;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo + 1) >> 1);
            if (At(mid) > value) hi = mid - 1;
            else lo = mid;
        }
        cursor = lo;
        return _segments[lo];
    }
}
