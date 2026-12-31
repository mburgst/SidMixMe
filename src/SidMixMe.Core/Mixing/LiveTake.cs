namespace SidMixMe.Mixing;

internal enum RecordMode { Touch, Latch, Write }

/// <summary>One non-destructive pass over an arranged (not wall clock) interval.</summary>
internal sealed class LiveTake(Clip original, PatternLane lane, int track, RecordMode mode, double from, double to)
{
    private readonly List<List<CurvePoint>> _strokes = [];
    private bool _down;
    private List<CurvePoint>? _preview, _active;
    private int _offset, _kept;
    private double _until;

    internal static (double Min, double Max, double Neutral) Bounds(PatternLane lane) => lane switch
    {
        PatternLane.Filter => (-1, 1, 0),
        PatternLane.Tempo => (0.5, 2, 1),
        _ => (0, 2, 1)
    };

    internal static Curve Target(Clip clip, PatternLane lane, int track) => lane switch
    {
        PatternLane.Volume => clip.Volume,
        PatternLane.Bass => clip.Bass.Curve,
        PatternLane.Mid => clip.Mid.Curve,
        PatternLane.Treble => clip.Treble.Curve,
        PatternLane.Filter => clip.FilterCurve,
        PatternLane.Tempo => clip.Tempo,
        PatternLane.Voices when track >= 0 && track % Clip.TracksPerChip != 3 => clip.Tracks[track].Volume,
        _ => throw new ArgumentOutOfRangeException(nameof(lane))
    };

    internal bool Started => _strokes.Count > 0;
    internal void Move(double at, double value)
    {
        if (!double.IsFinite(at) || !double.IsFinite(value)) return;
        at = Math.Clamp(at, from, to);
        var limits = Bounds(lane);
        value = Math.Clamp(value, limits.Min, limits.Max);
        if (!Started || !_down && mode == RecordMode.Touch) _strokes.Add([]);
        var points = _strokes[^1];
        if (!_down && points.Count > 0 && at > points[^1].At + 0.01)
            points.Add(new(at - 0.005, points[^1].Value));
        _down = true;
        if (points.Count > 0 && at <= points[^1].At + 0.001)
            points[^1] = new(points[^1].At, value);
        else if (points.Count >= 2 && ExtendsLine(points[^2], points[^1], at, value))
            points[^1] = new(at, value);
        else
            points.Add(new(at, value));
    }

    private static bool ExtendsLine(CurvePoint a, CurvePoint b, double at, double value)
    {
        double expected = a.Value + (value - a.Value) * (b.At - a.At) / (at - a.At);
        return Math.Abs(expected - b.Value) < 1e-12;
    }

    internal void Lift() => _down = false;

    // The monitor owns one private mutable preview. Published audio plans copy
    // this list, so editing its tail cannot change the active playback plan.
    // Everything except the most recent point is immutable during a stroke.
    private bool ContinuePreview(Curve target, double until)
    {
        var points = target.Points;
        if (_active is null || _active != _strokes[^1] || points != _preview || until != _until ||
            _active[^1].At > until) return false;
        int next = _offset + _kept - 1;
        points.RemoveRange(next, target.UpperBound(until) - next);
        for (int i = _kept - 1; i < _active.Count; ++i)
            points.Insert(next++, _active[i]);
        if (_active[^1].At < until) points.Insert(next, new(until, _active[^1].Value));
        _kept = _active.Count;
        return true;
    }

    // A final render always starts from the original, including untouched gaps.
    internal void Render(Clip destination, double until, bool snap, bool smooth, bool monitor = false)
    {
        var target = Target(destination, lane, track);
        bool held = monitor && !snap && !smooth && Started && (_down || mode != RecordMode.Touch);
        if (held && ContinuePreview(target, until)) return;
        double neutral = Bounds(lane).Neutral;
        var curve = Target(original, lane, track).Copy();
        double Grid(double at) => Math.Clamp(snap ? Beats.Snap(original, at) : at, from, to);
        foreach (var stroke in _strokes)
        {
            var line = new SortedDictionary<double, double>();
            for (int i = 0; i < stroke.Count; i++)
            {
                double value = stroke[i].Value;
                if (smooth && i > 0 && i < stroke.Count - 1)
                    value = (stroke[i - 1].Value + 2 * value + stroke[i + 1].Value) / 4;
                line[Grid(stroke[i].At)] = value;
            }
            if (mode == RecordMode.Write) line[from] = stroke[0].Value;
            // The audio writer is ahead of the slider's audible timestamp.
            // Extend only the live audition while the control is held.
            if (mode != RecordMode.Touch || monitor && _down && stroke == _strokes[^1])
                line[Math.Clamp(until, line.Last().Key, to)] = stroke[^1].Value;
            double start = line.First().Key, end = line.Last().Key;
            double left = Math.Max(0, start - 0.005), right = end + 0.005;
            double before = curve.At(left, neutral), after = curve.At(right, neutral);
            int begin = curve.UpperBound(Math.BitDecrement(start)), next = curve.UpperBound(end);
            // Existing nodes within 5 ms make their own guard. Punching a
            // selection must never erase adjacent transients.
            bool addLeft = left < start && (begin == 0 || curve.Points[begin - 1].At < left);
            bool addRight = next == curve.Points.Count || curve.Points[next].At > right;
            curve.Points.RemoveRange(begin, next - begin);
            var replacement = new List<CurvePoint>(line.Count + 2);
            if (addLeft) replacement.Add(new(left, before));
            foreach (var (time, value) in line) replacement.Add(new(time, value));
            if (addRight) replacement.Add(new(right, after));
            curve.Points.InsertRange(begin, replacement);
        }
        target.Points = curve.Points;
        _active = null;
        if (held && until >= _strokes[^1][^1].At && until <= to)
        {
            _active = _strokes[^1];
            _preview = curve.Points;
            _offset = curve.UpperBound(_active[0].At) - 1;
            _kept = _active.Count;
            _until = until;
        }
    }
}
