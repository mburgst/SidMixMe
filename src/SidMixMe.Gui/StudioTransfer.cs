using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed record TransferRow(string Label, VariantEdge? Edge, string? Conflict)
{
    public override string ToString() => Edge?.ToString() ?? $"{Conflict}   ·   {Label}";
}

// Only transfer the transition recipes. Keep the current sources, samples,
// project options and locks. The preview is also the object committed to history.
internal sealed record StudioTransfer(Mix Source, Mix Result, VariantEdge[] Edges)
{
    internal static TransferRow[] Describe(Mix source, Mix saved, VariantComparison differences)
    {
        var locked = Blend.Protected(source);
        var recipes = differences.Choices.ToLookup(e => (e.From, e.To));
        return StudioComparison.Rows(source, saved, CompareBy.Transition).Select(Row).ToArray();

        TransferRow Row(StudioRow row)
        {
            if (row.Current == null || row.Draft == null || row.OutgoingA == null || row.OutgoingB == null)
                return new(row.Label, null, "Pair only in one draft");
            if (locked.Contains(row.Current) || locked.Contains(row.OutgoingA))
                return new(row.Label, null, "Locked in current draft");
            var edge = recipes[(row.OutgoingA.Id, row.Current.Id)].FirstOrDefault();
            if (edge != null) return new(row.Label, edge, null);
            bool empty = row.Draft.Transition == null && (row.Draft.FadeIn == null || row.OutgoingB.FadeOut == null);
            return new(row.Label, null, empty ? "No saved recipe" : "Ambiguous occurrence");
        }
    }

    internal static StudioTransfer Build(Mix source, IEnumerable<VariantEdge> selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Always apply in playback order, independent of the order of selection.
        var order = source.Decks.OrderBy(c => c.Start).Index().ToDictionary(p => p.Item.Id, p => p.Index);
        var edges = selection.OrderBy(edge => order.GetValueOrDefault(edge.To, -1)).ToArray();
        if (edges.Length == 0 || edges.Select(e => e.To).Distinct().Count() != edges.Length)
            throw new InvalidOperationException("Choose distinct transitions to transfer.");
        var draft = source.WorkingCopy();
        foreach (var edge in edges)
        {
            token.ThrowIfCancellationRequested();
            if (edge.Apply(draft) == null)
                throw new InvalidOperationException($"Check locks, tune order, fades and trim points for {edge.Label}.");
        }
        token.ThrowIfCancellationRequested();
        MixProposal.CheckHighlights(draft.Setlist, draft.Clips);
        var pending = edges.ToDictionary(e => e.To);
        Clip? previous = null;
        foreach (Clip clip in draft.Decks.OrderBy(c => c.Start))
        {
            if (pending.TryGetValue(clip.Id, out var edge) &&
                (previous?.Id != edge.From || clip.Transition != edge.Recipe))
                throw new InvalidOperationException($"Another selection displaced {edge.Label}. Choose fewer transitions.");
            previous = clip;
        }
        return new(source, draft, edges);
    }
}
