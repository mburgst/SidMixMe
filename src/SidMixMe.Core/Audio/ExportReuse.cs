using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>In-memory checkpoints and a bounded persistent cache of finished level reports.
/// The render loop owns an independent copy of the saved DSP state.</summary>
internal sealed class ExportReuse
{
    private static readonly ConditionalWeakTable<StemService, History> Histories = new();
    internal static (int Levels, int Points) Count(StemService stems)
    {
        if (!Histories.TryGetValue(stems, out var history)) return default;
        lock (history.Gate) return (history.Levels.Count, history.Points.Count);
    }

    internal static void Clear(StemService stems, bool levels)
    {
        if (levels) MasterReportCache.Clear();
        if (!Histories.TryGetValue(stems, out var history)) return;
        lock (history.Gate)
        {
            if (levels) history.Levels.Clear();
            else history.Points.Clear();
        }
    }
    private sealed class History
    {
        internal readonly Lock Gate = new();
        internal readonly List<(long At, string Key, MixRenderer State)> Points = [];
        internal readonly List<(ExportWindow Window, string Key, MasterReport Report)> Levels = [];
    }

    private readonly History _history;
    private readonly (long First, string Key)[] _prefixes;
    private readonly string _empty;
    private readonly string _machine;

    public ExportReuse(StemService stems, MixPlan plan, IReadOnlyDictionary<string, string> verified)
    {
        _history = Histories.GetValue(stems, static _ => new History());
        _machine = stems.MachineId;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(plan.Gain));
        _empty = Convert.ToHexString(hash.GetCurrentHash());
        _prefixes = new (long, string)[plan.Clips.Length];
        // At time t, include every contribution that could have entered the limiter.
        // Keep the summation order in the key even when clips were stored out of order.
        int i = 0;
        foreach (var (ordinal, slot) in plan.Clips.Index().OrderBy(p => p.Item.Clip.Start))
        {
            var c = slot.Clip;
            var input = new { ordinal, source = verified[c.File], slot.IsExact, clip = c };
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(input, Mix.Json));
            long first = (long)Math.Ceiling(c.Start * Player.SampleRate);
            _prefixes[i++] = (first, Convert.ToHexString(hash.GetCurrentHash()));
        }
    }

    private string Prefix(long frame)
    {
        int i = _prefixes.Length;
        while (i > 0 && _prefixes[i - 1].First >= frame + Limiter.Delay) i--;
        return i > 0 ? _prefixes[i - 1].Key : _empty;
    }

    internal long Resume(long start, ref MixRenderer renderer)
    {
        if (start < ExportWindow.Block) return 0;
        long best = 0;
        MixRenderer? candidate = null;
        lock (_history.Gate)
        {
            foreach (var point in _history.Points)
                if (point.At <= start && point.At > best && point.Key == Prefix(point.At))
                    (best, candidate) = (point.At, point.State);
        }
        if (candidate is null) return 0;
        renderer = candidate.Checkpoint()!;
        return best;
    }

    // Save at coarse intervals and at the exact block containing a requested cut.
    internal void Remember(long at, long start, MixRenderer renderer)
    {
        if (at == 0 || (at % (256 * ExportWindow.Block) != 0 && at != start / ExportWindow.Block * ExportWindow.Block)) return;
        string key = Prefix(at);
        lock (_history.Gate)
        {
            if (_history.Points.Any(p => p.At == at && p.Key == key)) return;
            if (renderer.Checkpoint() is not { } state) return;
            if (_history.Points.Count >= 96) _history.Points.RemoveAt(0);
            _history.Points.Add((at, key, state));
        }
    }

    internal MasterReport Measure(MixPlan plan, MixRange? range, Action<double> progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var window = ExportWindow.Of(plan.Length, range);
        long end = window.RenderEnd(plan.Length);
        string key = Prefix(end) + "/" + end;
        MasterReport? found = null;
        lock (_history.Gate)
        {
            foreach (var item in _history.Levels)
                if (item.Window == window && item.Key == key) { found = item.Report; break; }
        }
        if (found is not null) { progress(1); return found; }
        string identity = MasterReportCache.Key(_machine, key, window);
        var measured = MasterReportCache.Read(identity);
        if (measured is null)
        {
            measured = MasterCheck.Measure(plan, progress, cancel, range, this);
            cancel.ThrowIfCancellationRequested();
            MasterReportCache.Store(identity, measured);
        }
        else progress(1);
        cancel.ThrowIfCancellationRequested();
        lock (_history.Gate)
        {
            if (_history.Levels.Count >= 12) _history.Levels.RemoveAt(0);
            _history.Levels.Add((window, key, measured));
        }
        return measured;
    }
}
