namespace SidMixMe.Mixing;

/// <summary>Multiple-choice interval scheduling on the heard duration. A candidate owns
/// either one deck or one adjacent pair. Keep the unrounded time on every path so
/// quantisation only limits the search, never the displayed or exported duration.</summary>
internal static class TargetSelection
{
    private sealed record Step(double Delta, int Count, int Cost, TargetEdit? Edit, Step? Previous);

    internal static TargetEdit[] Combine(IEnumerable<TargetEdit> choices, double error, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        const int capacity = 1024;
        var empty = new Step(0, 0, 0, null, null);
        Dictionary<long, Step> best = new() { [0] = empty }, earlier = best;
        var groups = choices.ToLookup(e => e.Last);
        int last = groups.Select(g => g.Key).DefaultIfEmpty(-1).Max();
        double Distance(double delta) => Math.Round(Math.Abs(error + delta), 6);
        for (int i = 0; i <= last; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (!groups.Contains(i)) { earlier = best; continue; }
            var next = new Dictionary<long, Step>(best);
            foreach (var edit in groups[i])
            {
                cancel.ThrowIfCancellationRequested();
                // For a two-deck change the previous deck must still be free.
                foreach (var prefix in (edit.Index == i ? best : earlier).Values)
                {
                    double total = prefix.Delta + edit.Delta;
                    long bin = (long)Math.Round(total * 50);
                    int cost = prefix.Cost + edit.Penalty;
                    if (next.TryGetValue(bin, out var saved) &&
                        (Distance(saved.Delta), saved.Count, saved.Cost).CompareTo(
                            (Distance(total), prefix.Count + 1, cost)) <= 0) continue;
                    next[bin] = new(total, prefix.Count + 1, cost, edit, prefix);
                }
            }
            earlier = best;
            if (next.Count > capacity)
            {
                // Leave room for short paths and the empty plan. A later repeat
                // can compensate an earlier overshoot (or vice versa).
                best = next.OrderBy(p => Distance(p.Value.Delta)).Take(capacity * 3 / 4)
                    .Concat(next.OrderBy(p => p.Value.Count).ThenBy(p => p.Value.Cost).Take(capacity / 4))
                    .DistinctBy(p => p.Key).ToDictionary();
                best[0] = empty;
            }
            else best = next;
        }
        var winner = best.Values.MinBy(p => (Distance(p.Delta), p.Count, p.Cost))!;
        List<TargetEdit> path = [];
        for (var s = winner; s.Edit != null; s = s.Previous!) path.Add(s.Edit);
        path.Reverse();
        return [.. path];
    }
}
