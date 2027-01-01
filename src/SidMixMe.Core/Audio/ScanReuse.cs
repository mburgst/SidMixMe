namespace SidMixMe.Audio;

internal sealed partial class ExportReuse
{
    // The disk and session copies use one verified representation. The same
    // envelope contains mixer state, filters, partial blocks and active warnings.
    private sealed record ScanPoint(long Frame, string Key, byte[] Data);

    internal long ReusedFrames { get; private set; }

    internal long ResumeScan(long end, ref MixRenderer renderer, ref MasterCheck meter)
    {
        ReusedFrames = 0;
        if (_ids.Length != _ordinals.Count) return 0;
        ScanPoint? best = null;
        lock (_history.Gate)
        {
            foreach (var point in _history.Scans)
                if (point.Frame < end && point.Frame > (best?.Frame ?? 0) && point.Key == PointKey(point.Frame))
                    best = point;
        }
        var disk = MixerPointCache.Latest(best?.Frame ?? 0, end - 1, PointKey, _ids, scan: true);
        if (disk is { State: not null, Meter: not null })
        {
            renderer = disk.State;
            meter = disk.Meter;
            return ReusedFrames = disk.Frame;
        }
        if (best == null || MixerPointCache.Decode(best.Data, best.Key, best.Frame, _ids, true, out var saved) is not { } state
            || saved == null) return 0;
        renderer = state;
        meter = saved;
        return ReusedFrames = best.Frame;
    }

    internal void SaveScan(long frame, long end, MixRenderer renderer, MasterCheck meter)
    {
        // At most 20 checkpoints per full measurement, spaced by at least
        // four blocks. Prefix includes cumulative ducking and look-ahead.
        const int budget = 16 * 1024 * 1024;
        const long bucket = 20 * ExportWindow.Block;
        long step = Math.Max(4L, (end + bucket - 1) / bucket) * ExportWindow.Block;
        if (frame == 0 || frame % step != 0 || _ids.Length != _ordinals.Count || meter.HistorySize > budget / 4) return;
        string key = PointKey(frame);
        lock (_history.Gate)
            if (_history.Scans.Any(p => p.Key == key)) return;
        if (MixerPointCache.Encode(renderer, key, _ordinals, meter) is not { } data) return;
        lock (_history.Gate)
        {
            var points = _history.Scans;
            if (points.Any(p => p.Key == key)) return;
            points.Add(new(frame, key, data));
            int total = points.Sum(p => p.Data.Length);
            while (points.Count > 48 || total > budget)
            {
                total -= points[0].Data.Length;
                points.RemoveAt(0);
            }
        }
        MixerPointCache.Store(key, frame, data, scan: true);
    }
}
