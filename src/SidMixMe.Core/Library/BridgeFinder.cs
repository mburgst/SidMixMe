using SidMixMe.Mixing;
using SidMixMe.Audio;
using SidMixMe.Sid;
using System.Text.Json;

namespace SidMixMe.Library;

/// <summary>A private arrangement including both handovers. Prefer a good weakest
/// transition to one excellent match followed by an unusable one.</summary>
internal sealed record BridgeTrial(Clip Candidate, Mix Plan, int Index, TransitionRating Into, TransitionRating Out)
{
    internal Clip Played => Plan.Clips[Index];
    internal bool HasInto => Index > 0;
    internal bool HasOut => Index + 1 < Plan.Decks.Count();
    internal double PlayTime => MixPlan.EndOf(Played) - Played.Start;
    internal double? Energy => EnergyGoal.Activity(Played, Played.Out);
    internal double Duration { get; } = AutoMix.Duration(Plan.Clips);
    internal int Score => !HasInto ? Out.Score : !HasOut ? Into.Score :
        (2 * Math.Min(Into.Score, Out.Score) + Math.Max(Into.Score, Out.Score)) / 3;

    internal double Fit(BridgeTrial? current)
    {
        if (current == null) return Score;
        double energy = Math.Abs(Energy - current.Energy ?? 0);
        double length = Math.Abs(PlayTime - current.PlayTime) / Math.Max(1, current.PlayTime);
        double goal = Plan.Options?.TargetSeconds is > 0 and int target ? target : current.Duration;
        return Score - energy * 18 - 12 * Math.Min(1, length) - Math.Min(14, Math.Abs(Duration - goal) * 0.3);
    }
}

internal static class BridgeFinder
{
    // A fast first pass over the browser index. Unknown values never imply a match.
    internal static double Cost(Clip? a, TuneFact candidate, Clip? b, AutoMixOptions options)
    {
        double Edge(Clip other)
        {
            if (candidate.Bpm is not double tempo || other.Bpm is not double bpm) return 300;
            double ratio = Beats.Fold(bpm / tempo);
            double gap = Math.Abs(Math.Log2(ratio));
            double limit = options.MaxTempoPercent > 0 ? options.MaxTempoPercent / 100.0 : double.PositiveInfinity;
            var otherLimit = other.TempoLimits(options.MaxTempoPercent);
            bool free = ratio * (1 - otherLimit.Down) > 1 + limit + 1e-9 || (1 - limit) / ratio > 1 + otherLimit.Up + 1e-9;
            int? distance = MusicKey.Distance(MusicKey.OfClip(other), candidate.Key);
            double harmony = distance is int d ? 2 * d : other.Key is null || candidate.Key is null ? 8 : 26;
            return (free ? 160 : 0) + harmony + 85 * gap;
        }
        double left = a == null ? 0 : Edge(a), right = b == null ? 0 : Edge(b);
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
        return Rate(list[index], index, mix, options);
    }

    internal static BridgeTrial Rate(Clip candidate, int index, Mix mix, AutoMixOptions options)
    {
        TransitionRating Side(int i) => Blend.Edge(mix.Clips[i], mix.Clips[i + 1], options);
        return new(candidate, mix, index,
            index > 0 ? Side(index - 1) : new(0, "Opening tune.", 0),
            index + 1 < mix.Decks.Count() ? Side(index) : new(0, "Closing tune.", 0));
    }

    internal static bool CanReplace(Mix mix, int index, bool timeline)
    {
        if (index < 0 || index >= mix.Setlist.Count || mix.Setlist.Count < 2) return false;
        string id = mix.Setlist[index].Id;
        var order = mix.Decks.OrderBy(c => c.Start).ToList();
        int at = order.FindIndex(c => c.SourceId == id);
        if (at < 0) return !timeline;
        var old = order[at];
        if (Blend.Protected(mix).Contains(old) || old.Transition != null || order.ElementAtOrDefault(at + 1)?.Transition != null)
            return false;
        if (!timeline) return true;
        return order.Select(c => c.SourceId).SequenceEqual(mix.Setlist.Select(c => c.Id))
            && MixUpdate.StillAutomatic(old);
    }

    /// <summary>A fresh identity keeps the removed occurrence out of Update.
    /// Pin, time and tempo preferences belong to the slot, cues and grids to the SID.</summary>
    internal static BridgeTrial Replace(IReadOnlyList<Clip> source, int index, Clip alternative, AutoMixOptions options,
        double gain, Mix? timeline, int colours, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var old = source[index];
        var candidate = alternative.Copy();
        candidate.Pinned = old.Pinned;
        candidate.MaxSeconds = old.MaxSeconds;
        candidate.SkipLeveling = old.SkipLeveling;
        candidate.TempoLimit = old.TempoLimit;
        candidate.Directional = old.Directional;
        candidate.ProtectTempo = old.ProtectTempo;
        Clip[] list = [.. source];
        list[index] = candidate;
        if (timeline == null) return Build(list, index, options, gain, token);
        if (!CanReplace(timeline, index, true)) throw new InvalidOperationException("The selected timeline tune is protected or edited.");
        var clips = AutoMix.Plan(list, options, timeline, colours, token).Clips;
        if (!clips.Where(c => c.Sample is null).Select(c => c.SourceId).SequenceEqual(list.Select(c => c.Id)))
            throw new InvalidOperationException("The update would change a protected tune.");
        return Rate(candidate, index, new Mix { Clips = clips, Gain = gain, Options = options }, options);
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
