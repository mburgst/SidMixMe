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
    internal SelectedMix? Accepted { get; set; }
    internal Mix? Timed { get; set; }
    internal Mix? StudioDraft { get; set; }
    internal bool TimelineOnly { get; set; }
    internal static MixProposal ForSelection(Mix before, AutoMixOptions options)
    {
        var summary = PlanSummary.Of(before, options);
        return new(before, before, summary, summary, null);
    }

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
        var proposed = new Mix { Clips = clips, Gain = before.Gain, Options = options with { Preview = null } };
        if (!sort) CheckHighlights(source, clips);
        cancel.ThrowIfCancellationRequested();
        return new(compare, proposed, PlanSummary.Of(compare, options), PlanSummary.Of(proposed, options), order);
    }
    internal static void CheckHighlights(IReadOnlyList<Clip> source, IReadOnlyList<Clip> clips)
    {
        if (!source.Any(c => c.HasHighlights)) return;
        var bySource = clips.Where(c => c.Sample == null).ToLookup(c => c.SourceId);
        foreach (Clip entry in source.Where(c => c.HasHighlights))
            foreach (MixRange part in entry.MustPlay!)
                if (!bySource[entry.Id].Any(c => c.Song == entry.Song &&
                    (c.FadeIn?.To ?? c.In) <= c.Expand(part.From, false) + 1e-6 &&
                    (c.FadeOut?.From ?? c.Out) >= c.Expand(part.To, true) - 1e-6))
                    throw new InvalidOperationException($"Must Play in {entry.Title} conflicts with an edit or lock. Adjust the range, unlock the transition or rebuild.");
    }
}
