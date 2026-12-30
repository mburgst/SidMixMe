using SidMixMe.Mixing;
using SidMixMe.Sid;
using System.Text.Json;

namespace SidMixMe.Library;

/// <summary>A private arrangement including both handovers. Prefer a good weakest
/// transition to one excellent match followed by an unusable one.</summary>
internal sealed record BridgeTrial(Clip Candidate, Mix Plan, int Index, TransitionRating Into, TransitionRating Out)
{
    internal int Score => (2 * Math.Min(Into.Score, Out.Score) + Math.Max(Into.Score, Out.Score)) / 3;
}

internal static class BridgeFinder
{
    // A fast first pass over the browser index. Unknown values never imply a match.
    internal static double Cost(Clip a, TuneFact candidate, Clip b, AutoMixOptions options)
    {
        double Edge(Clip other)
        {
            if (candidate.Bpm is not double tempo || other.Bpm is not double bpm) return 300;
            double gap = Math.Abs(Math.Log2(Beats.Fold(bpm / tempo)));
            double limit = options.MaxTempoPercent / 100.0;
            bool free = limit > 0 && Math.Pow(2, gap) * (1 - limit) > 1 + limit + 1e-9;
            int? distance = MusicKey.Distance(MusicKey.OfClip(other), candidate.Key);
            double harmony = distance is int d ? 2 * d : other.Key is null || candidate.Key is null ? 8 : 26;
            return (free ? 160 : 0) + harmony + 85 * gap;
        }
        double left = Edge(a), right = Edge(b);
        return 2 * Math.Max(left, right) + Math.Min(left, right);
    }

    /// <summary>Use the actual setlist, not a local median or a separate time budget
    /// for the three tracks. Only private copies of the inputs may change.</summary>
    internal static BridgeTrial Try(IReadOnlyList<Clip> source, int index, Clip candidate,
        AutoMixOptions options, double gain, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (index <= 0 || index >= source.Count) throw new ArgumentOutOfRangeException(nameof(index));
        List<Clip> list = [.. source];
        list.Insert(index, candidate);
        return Build(list, index, options, gain, token);
    }

    internal static BridgeTrial Build(IReadOnlyList<Clip> list, int index, AutoMixOptions options,
        double gain, CancellationToken token)
    {
        var mix = new Mix { Clips = AutoMix.Build(list, options, token).Clips, Gain = gain, Options = options };
        var (into, exit) = Blend.BridgeTransitions(mix, index);
        return new(list[index], mix, index, AutoMix.Rate(into, options), AutoMix.Rate(exit, options));
    }
}

/// <summary>One immutable setlist generation and gap per window. Reuse the
/// ordered inputs and the most recent exact arrangements across searches,
/// including when the user changes only the shortlist filters. Global medians,
/// levelling and target duration must still use all tunes on a cache miss.</summary>
internal sealed class BridgePlans
{
    private readonly string _snapshot;
    private readonly Clip[] _inputs;
    private readonly int _gap;
    private readonly AutoMixOptions _options;
    private readonly double _gain;
    private readonly List<(string Key, BridgeTrial Trial)> _recent = [];
    internal int Hits { get; private set; }

    private BridgePlans(string snapshot, IReadOnlyList<Clip> source, int gap, AutoMixOptions options, double gain)
    {
        (_snapshot, _gap, _options, _gain) = (snapshot, gap, options, gain);
        _inputs = [.. source.Take(gap), new Clip(), .. source.Skip(gap)];
    }

    // Prepared on the background worker once per dialog, not once per candidate.
    // Analysis is derived and is therefore absent from the serialised project.
    internal static BridgePlans Prepare(BridgePlans? before, IReadOnlyList<Clip> source, int gap,
        AutoMixOptions options, double gain)
    {
        if (gap <= 0 || gap >= source.Count) throw new ArgumentOutOfRangeException(nameof(gap));
        string snapshot = JsonSerializer.Serialize(source, Mix.Json);
        if (before is not null && before._gap == gap && before._gain == gain && before._options == options &&
            before._snapshot == snapshot && source.Select(c => c.Analysis)
                .SequenceEqual(before._inputs.Where((_, i) => i != gap).Select(c => c.Analysis))) return before;
        return new(snapshot, source.Select(c => c.Copy()).ToArray(), gap, options, gain);
    }

    internal BridgeTrial Evaluate(Clip candidate, CancellationToken token)
    {
        // A cancelled dialog may briefly share its planner with the next
        // dialog. All evaluation runs on a worker, never on the UI thread.
        lock (_recent) return EvaluateCore(candidate, token);
    }

    private BridgeTrial EvaluateCore(Clip candidate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // A newly created candidate has a random clip ID, but its source
        // fingerprint, subtune, grid, hot cues and sound settings are stable.
        var keyClip = candidate.Copy();
        keyClip.Id = "";
        string key = JsonSerializer.Serialize(keyClip, Mix.Json);
        int i = _recent.FindIndex(item => item.Key == key && item.Trial.Candidate.Analysis == candidate.Analysis);
        if (i >= 0)
        {
            Hits++;
            var item = _recent[i];
            _recent.RemoveAt(i);
            _recent.Add(item);
            return item.Trial;
        }
        _inputs[_gap] = candidate;
        var result = BridgeFinder.Build(_inputs, _gap, _options, _gain, token);
        token.ThrowIfCancellationRequested();
        _recent.Add((key, result));
        if (_recent.Count > Math.Clamp(3000 / _inputs.Length, 2, 24)) _recent.RemoveAt(0);
        return result;
    }
}
