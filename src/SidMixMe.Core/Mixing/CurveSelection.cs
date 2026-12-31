namespace SidMixMe.Mixing;

/// <summary>A group of ordered control points delimited by two arranged times.</summary>
internal readonly record struct CurveSelection(double From, double To)
{
    internal int Count(Curve curve) => Math.Max(0, curve.UpperBound(To) - curve.UpperBound(Math.BitDecrement(From)));

    // Apply one transform to the entire selection. Stop the group at a
    // neighbour or lane limit rather than collapsing individual points.
    internal Curve Transform(Curve source, PatternLane lane, double low, double high,
        double time, double value, double width, double height, out CurveSelection moved)
    {
        moved = this;
        int a = source.UpperBound(Math.BitDecrement(From)), b = source.UpperBound(To);
        if (b <= a || width <= 0 || height <= 0 || !double.IsFinite(time + value + width + height))
            return source;
        var points = source.Points;
        var limits = LiveTake.Bounds(lane);
        double left = points[a].At, right = points[b - 1].At;
        double min = a == 0 ? low : Math.Max(low, Math.Min(left, points[a - 1].At + 1e-6));
        double max = b == points.Count ? high : Math.Min(high, Math.Max(right, points[b].At - 1e-6));
        if (max < min) return source;
        double scaled = Math.Min((right - left) * width, max - min);
        double start = Math.Clamp(left + time - (scaled - (right - left)) / 2, min, Math.Max(min, max - scaled));
        double bottom = points[a].Value, top = bottom;
        for (int i = a + 1; i < b; i++)
        {
            bottom = Math.Min(bottom, points[i].Value);
            top = Math.Max(top, points[i].Value);
        }
        // Older projects may have points outside the current slider range.
        // Leave those values exactly as they were during horizontal editing.
        bool vertical = value != 0 || height != 1;
        double pivot = lane == PatternLane.Tempo ? 1 : 0;
        if (vertical)
        {
            if (top > bottom) height = Math.Min(height, (limits.Max - limits.Min) / (top - bottom));
            double floor = limits.Min - (pivot + (bottom - pivot) * height);
            double ceiling = limits.Max - (pivot + (top - pivot) * height);
            value = Math.Clamp(value, floor, Math.Max(floor, ceiling));
        }
        bool horizontal = time != 0 || width != 1;
        Curve result = source.Copy();
        for (int i = a; i < b; ++i)
        {
            var p = points[i];
            double t = !horizontal ? p.At : right <= left ? start :
                Math.Clamp(start + (p.At - left) / (right - left) * scaled, min, max);
            double v = !vertical ? p.Value : Math.Clamp(pivot + (p.Value - pivot) * height + value, limits.Min, limits.Max);
            result.Points[i] = new(t, v);
        }
        if (horizontal)
            moved = new(Math.Min(result.Points[a].At, Math.Max(min, From + result.Points[a].At - left)),
                Math.Max(result.Points[b - 1].At, Math.Min(max, To + result.Points[b - 1].At - right)));
        return result;
    }

    /// <summary>Build the exact curve shared by the graph, B audition and Apply.
    /// Always read the unprocessed copy so toggling an option is reversible.</summary>
    internal Curve Process(Clip clip, Curve raw, bool snap, bool smooth)
    {
        if (!snap && !smooth) return raw;
        int a = raw.UpperBound(Math.BitDecrement(From)), b = raw.UpperBound(To);
        if (b <= a) return raw;
        Curve result = new();
        var output = result.Points;
        output.EnsureCapacity(raw.Points.Count);
        for (int i = 0; i < raw.Points.Count; ++i)
        {
            var p = raw.Points[i];
            if (i < a || i >= b) { output.Add(p); continue; }
            double v = smooth && i > a && i + 1 < b
                ? (raw.Points[i - 1].Value + 2 * p.Value + raw.Points[i + 1].Value) / 4
                : p.Value;
            // Keep selection boundaries fixed. Two moves landing on one beat
            // use the most recent value unless the first is a boundary.
            double t = snap && p.At != From && p.At != To ? Math.Clamp(Beats.Snap(clip, p.At), From, To) : p.At;
            if (snap && output.Count > a && t <= output[^1].At)
            {
                if (output[^1].At != From) output[^1] = new(output[^1].At, v);
            }
            else output.Add(new(t, v));
        }
        return result;
    }
}
