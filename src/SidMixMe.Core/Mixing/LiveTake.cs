namespace SidMixMe.Mixing;

internal enum RecordMode { Touch, Latch, Write }

/// <summary>One non-destructive pass over an arranged (not wall clock) interval.</summary>
internal sealed class LiveTake(Clip original, PatternLane lane, int track, RecordMode mode, double from, double to)
{
    private readonly List<List<CurvePoint>> _strokes = [];
    private bool _down;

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
        value = Math.Clamp(value, lane == PatternLane.Filter ? -1 : lane == PatternLane.Tempo ? 0.5 : 0,
            lane == PatternLane.Filter ? 1 : 2);
        if (!Started || !_down && mode == RecordMode.Touch) _strokes.Add([]);
        var points = _strokes[^1];
        if (!_down && points.Count > 0 && at > points[^1].At + 0.01)
            points.Add(new(at - 0.005, points[^1].Value));
        _down = true;
        if (points.Count > 0 && at <= points[^1].At + 0.001)
            points[^1] = new(points[^1].At, value);
        else if (points.Count >= 2 && points[^2].Value == value && points[^1].Value == value)
            points[^1] = new(at, value);
        else
            points.Add(new(at, value));
    }

    internal void Lift() => _down = false;

    // Apply to a fresh copy. Repeated monitor updates never build on a previous preview.
    internal void Render(Clip destination, double until, bool snap, bool smooth, bool monitor = false)
    {
        double neutral = lane == PatternLane.Filter ? 0 : 1;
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
            int begin = curve.Points.FindIndex(p => p.At >= left);
            if (begin < 0) begin = curve.Points.Count;
            int count = 0;
            while (begin + count < curve.Points.Count && curve.Points[begin + count].At <= right) count++;
            curve.Points.RemoveRange(begin, count);
            var replacement = new List<CurvePoint>(line.Count + 2);
            if (left < start) replacement.Add(new(left, before));
            foreach (var (time, value) in line) replacement.Add(new(time, value));
            replacement.Add(new(right, after));
            curve.Points.InsertRange(begin, replacement);
        }
        Target(destination, lane, track).Points = curve.Points;
    }
}
