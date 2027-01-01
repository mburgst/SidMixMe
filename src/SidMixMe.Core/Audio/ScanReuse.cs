namespace SidMixMe.Audio;

internal sealed partial class ExportReuse
{
    // Bounded, process-local meter and renderer pairs. Never splice old
    // measurements into a later block after a change: the limiter, IIR
    // filters, K weighting and current warnings can all outlive a clip.
    private sealed record ScanPoint(long Frame, string Key, byte[] Audio, MasterCheck Meter)
    {
        internal int Bytes => Audio.Length + Meter.HistorySize;
    }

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
        if (best == null || MixerPointCache.Decode(best.Audio, best.Key, best.Frame, _ids) is not { } state) return 0;
        renderer = state;
        meter = best.Meter.Snapshot();
        return ReusedFrames = best.Frame;
    }

    internal void SaveScan(long frame, long end, MixRenderer renderer, MasterCheck meter)
    {
        // At most 20 checkpoints per full measurement, spaced by at least
        // four blocks. Prefix includes cumulative ducking and look-ahead.
        const int budget = 16 * 1024 * 1024;
        const long bucket = 20 * ExportWindow.Block;
        long step = Math.Max(4L, (end + bucket - 1) / bucket) * ExportWindow.Block;
        if (frame == 0 || frame % step != 0 || _ids.Length != _ordinals.Count || meter.HistorySize > budget / 2) return;
        string key = PointKey(frame);
        if (MixerPointCache.Encode(renderer, key, _ordinals) is not { } data) return;
        var point = new ScanPoint(frame, key, data, meter.Snapshot());
        lock (_history.Gate)
        {
            var points = _history.Scans;
            if (points.Any(p => p.Key == key)) return;
            points.Add(point);
            int total = points.Sum(p => p.Bytes);
            while (points.Count > 48 || total > budget)
            {
                total -= points[0].Bytes;
                points.RemoveAt(0);
            }
        }
    }
}
