using SidMixMe.Mixing;
using SidMixMe.Sid;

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
        var mix = new Mix { Clips = AutoMix.Build(list, options, token).Clips, Gain = gain, Options = options };
        var pairs = Blend.Transitions(mix);
        return new(candidate, mix, index, AutoMix.Rate(pairs[index - 1], options), AutoMix.Rate(pairs[index], options));
    }
}
