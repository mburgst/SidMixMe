namespace SidMixMe.Mixing;

internal enum TimingPriority { Closest, Balanced, Musical }

internal sealed record TimingPoint(string Label, int Index, string Title, double Start, double Target)
{
    internal double Shift(TargetEdit edit) => edit.Last < Index ? edit.Delta :
        edit.Last == Index && edit.Right != null ? edit.Right.Start - Start : 0;
}

internal sealed record TimingOption(TargetEdit[] Changes, double Seconds, int Penalty, string Milestones)
{
    public override string ToString() =>
        $"{Seconds:+0.###;-0.###;0} s from target   ·   {Changes.Length} {(Changes.Length == 1 ? "edit" : "edits")}   ·   cost {Penalty}   ·   {Changes[0].Name}";
}

/// <summary>Multiple-choice interval scheduling on the heard duration. A candidate owns
/// either one deck or one adjacent pair. Quantisation only limits the search.
/// Each complete path keeps its unrounded length.</summary>
internal static class TargetSelection
{
    private sealed record Step(double Delta, int Count, int Cost, double Timing, TargetEdit? Edit, Step? Previous);

    internal static int Capacity(int decks) => decks switch { <= 16 => 8192, <= 64 => 4096, <= 256 => 2048, _ => 1024 };

    internal static TargetEdit[] Combine(IEnumerable<TargetEdit> choices, double error, CancellationToken cancel) =>
        Search(choices, error, TimingPriority.Closest, [], cancel, 1).FirstOrDefault()?.Changes ?? [];

    internal static TimingOption[] Search(IEnumerable<TargetEdit> choices, double error, TimingPriority priority,
        TimingPoint[] points, CancellationToken cancel, int limit = 3)
    {
        cancel.ThrowIfCancellationRequested();
        var empty = new Step(0, 0, 0, 0, null, null);
        Dictionary<long, Step> best = new() { [0] = empty }, earlier = best;
        var groups = choices.ToLookup(e => e.Last);
        int last = groups.Select(g => g.Key).DefaultIfEmpty(-1).Max();
        int capacity = Capacity(last + 1);
        double Distance(double delta) => Math.Round(Math.Abs(error + delta), 6);
        // Keep the exact solution for Closest. Balanced can trade half a second
        // for gentler edits. Musical prefers intact phrases within two seconds.
        double window = priority switch { TimingPriority.Closest => 0, TimingPriority.Balanced => 0.5, _ => 2 };
        (double, double, double, double) Rank(double delta, int count, int cost, double timing)
        {
            double gap = Distance(delta);
            return priority == TimingPriority.Closest
                ? (gap, timing, count, cost)
                : (Math.Max(0, gap - window), timing, cost + count * 2, gap);
        }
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
                    double timing = prefix.Timing;
                    // Earlier edits translate this entrance by prefix.Delta.
                    // After it is reached, later changes cannot move it again.
                    foreach (var point in points)
                    {
                        double shift = point.Shift(edit);
                        if (shift == 0) continue;
                        double before = point.Start + prefix.Delta - point.Target;
                        timing += Math.Abs(before + shift) - Math.Abs(before);
                    }
                    if (next.TryGetValue(bin, out var saved) &&
                        Rank(saved.Delta, saved.Count, saved.Cost, saved.Timing).CompareTo(
                            Rank(total, prefix.Count + 1, cost, timing)) <= 0) continue;
                    next[bin] = new(total, prefix.Count + 1, cost, timing, edit, prefix);
                }
            }
            earlier = best;
            if (next.Count > capacity)
            {
                // Leave room for short paths and the empty plan. A later repeat
                // can compensate an earlier overshoot (or vice versa).
                best = next.OrderBy(p => Rank(p.Value.Delta, p.Value.Count, p.Value.Cost, p.Value.Timing))
                    .Take(capacity * 3 / 4)
                    .Concat(next.OrderBy(p => p.Value.Count).ThenBy(p => p.Value.Cost).Take(capacity / 4))
                    .DistinctBy(p => p.Key).ToDictionary();
                best.TryAdd(0, empty);
            }
            else best = next;
        }
        var winners = best.Values.Where(p => p.Count > 0 &&
            (Distance(p.Delta) < Distance(0) ||
                points.Length > 0 && p.Timing < -0.001 && Distance(p.Delta) <= Math.Max(window, Distance(0))))
            .OrderBy(p => Rank(p.Delta, p.Count, p.Cost, p.Timing)).Take(limit);
        List<TimingOption> options = [];
        foreach (var winner in winners)
        {
            List<TargetEdit> path = [];
            for (var s = winner; s.Edit != null; s = s.Previous!) path.Add(s.Edit);
            path.Reverse();
            var labels = points.Select(p =>
            {
                double offset = p.Start + path.Sum(p.Shift) - p.Target;
                return $"{p.Label} · {p.Title} {offset:+0.##;-0.##;0} s";
            });
            options.Add(new([.. path], error + winner.Delta, winner.Cost, string.Join("   ·   ", labels)));
        }
        return [.. options];
    }
}
