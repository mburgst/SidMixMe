using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed record PlanSummary(double Duration, int Good, int Difficult, int Warnings, double MaxShift, int Locked)
{
    internal static PlanSummary Of(Mix mix, AutoMixOptions options)
    {
        var pairs = Blend.Transitions(mix);
        var ratings = pairs.Select(p => AutoMix.Rate(p, options)).ToArray();
        double shift = 0;
        foreach (Clip c in mix.Clips)
        {
            void Take(double at) => shift = Math.Max(shift, Math.Abs(c.Speed * c.Tempo.At(at) - 1));
            Take(c.In);
            Take(c.Out);
            foreach (var point in c.Tempo.Points)
                if (point.At >= c.In && point.At <= c.Out) Take(point.At);
        }
        return new(AutoMix.Duration(mix.Clips), ratings.Count(r => r.Score >= 75), ratings.Count(r => r.Score < 45),
            pairs.Count(p => p.HasIssue), shift, Blend.Protected(mix).Count);
    }
}

internal sealed record MixProposal(Mix Before, Mix After, PlanSummary Current, PlanSummary Proposed, List<Clip>? Order)
{
    internal static MixProposal Prepare(Mix before, AutoMixOptions options, int palette,
        bool update, bool sort, CancellationToken cancel)
    {
        List<Clip>? order = null;
        IReadOnlyList<Clip> source = before.Setlist;
        var compare = before;
        if (sort)
        {
            // Keep protected pairs together even when sorting a setlist after editing the timeline.
            var reserved = Blend.Protected(before);
            foreach (var c in before.Clips.Where(c => c.Transition is not null))
            {
                reserved.Add(c);
                if (Blend.Previous(before, c) is { } previous) reserved.Add(previous);
            }
            var pinned = reserved.Select(c => c.SourceId).OfType<string>().ToHashSet();
            var sortable = source.Select(c =>
            {
                Clip copy = c.Copy();
                copy.Pinned |= pinned.Contains(c.Id);
                return copy;
            }).ToArray();
            var result = AutoMix.InBestOrder(sortable, options, cancel);
            var positions = sortable.Index().ToDictionary(p => p.Item, p => p.Index);
            order = [.. result.Select(c => source[positions[c]])];
            compare = new Mix { Clips = AutoMix.Build(source, options, cancel).Clips, Gain = before.Gain };
            source = order;
        }
        var (clips, _) = AutoMix.Plan(source, options, update ? before : null, palette, cancel);
        var proposed = new Mix { Clips = clips, Gain = before.Gain, Options = options };
        cancel.ThrowIfCancellationRequested();
        return new(compare, proposed, PlanSummary.Of(compare, options), PlanSummary.Of(proposed, options), order);
    }
}
