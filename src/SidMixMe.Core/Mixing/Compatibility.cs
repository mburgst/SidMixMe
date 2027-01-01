using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

public sealed record TransitionRating(int Score, string Reason, double Overlap);

public static partial class AutoMix
{
    /// <summary>Use the actual transition engine on private copies. Trim, tempo
    /// curves, shorter fades, free fades and gaps all count in the duration.</summary>
    public static (double Seconds, TransitionRating[] Transitions) Estimate(IReadOnlyList<Clip> tunes, AutoMixOptions options, CancellationToken cancel = default)
        => Estimate(tunes, options, cancel, options.TargetSeconds > 0 ? new Blend.PlanCache() : null);

    internal static (double Seconds, TransitionRating[] Transitions) Estimate(IReadOnlyList<Clip> tunes,
        AutoMixOptions options, CancellationToken cancel, Blend.PlanCache? cache)
    {
        if (tunes.Count == 0) return (0, []);
        var mix = new Mix { Clips = Plan(tunes, options, null, 0, cancel, cache).Clips };
        return (mix.Clips.Max(MixPlan.EndOf), [.. Blend.Transitions(mix).Select(pair => Rate(pair, options))]);
    }

    private static double? Volume(Clip clip) => clip.Gain > 0
        ? clip.Analysis?.Loudness + clip.LevelDb + 20 * Math.Log10(clip.Gain) : null;

    private static string Identity(Clip c) => c.Analysis?.ContentId ?? c.Md5 ?? c.File;

    private static bool Repeated(Clip a, Clip b) => a.Song == b.Song && Identity(a).Length > 0
        && string.Equals(Identity(a), Identity(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static TransitionRating Rate(TransitionInfo pair, AutoMixOptions options, bool explain = true)
    {
        Clip a = pair.From, b = pair.To;
        double overlap = Math.Max(0, Math.Min(MixPlan.EndOf(a), MixPlan.EndOf(b)) - b.Start);
        bool repeated = Repeated(a, b);
        double? difference = Volume(a) - Volume(b);
        string? x = MusicKey.OfClip(a), y = MusicKey.OfClip(b);
        int? distance = MusicKey.Distance(x, y);
        double tempo = a.Bpm is double first && b.Bpm is double second ? Math.Abs(Math.Log2(Beats.Fold(first / second))) : 0;
        double bars = a.FadeOut is { } fade && a.Bpm is double grid ? (fade.To - fade.From) * grid / 240 : 0;
        double requested = b.Transition?.Bars ?? options.Bars;
        double penalty = pair.Kind switch
        {
            TransitionKind.Sequential => 90,
            TransitionKind.Faded when pair.HasIssue => 60,
            TransitionKind.Manual when pair.HasIssue => 60,
            TransitionKind.Matched => 30 * Math.Clamp(1 - bars / requested, 0, 1),
            _ => 0
        };
        double harmony = distance is int d ? 2 * d : x is null || y is null ? 8 : 26;
        penalty += tempo * 85 + OverlapFit.Cost(a, b, overlap, harmony, explain, out string local);
        if (difference is double db) penalty += Math.Min(30, 2 * Math.Abs(db));
        int score = (int)Math.Clamp(Math.Round(100 - penalty), 0, 100);
        if (!explain) return new(repeated ? 0 : score, "", overlap);
        string why = pair.Reason ?? pair.Kind switch
        {
            TransitionKind.Matched => $"Beat matched for {bars:0.#} bars.",
            TransitionKind.HardCut => "Hard cut.",
            _ => "Free fade."
        };
        if (repeated) why = "Same tune twice. " + why;
        if (x != null && y != null) why += $" {x} to {y}.";
        if (difference is double delta) why += $" {Math.Abs(delta):0.#} LU apart.";
        if (overlap > 0) why += $" {overlap:0.#} s overlap.";
        return new(repeated ? 0 : score, why + local, overlap);
    }

    /// <summary>Test pairs in playback order: the bars that fit from A into B
    /// need not fit the other way round. Use the same loudness target for all.</summary>
    public static List<Clip> InBestOrder(IReadOnlyList<Clip> tunes, AutoMixOptions options, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        int count = tunes.Count;
        if (count < 3 || tunes.Skip(1).Count(c => !c.Pinned) < 2) return [.. tunes];
        Clip[] prepared = [.. tunes.Select(c => c.Copy())];
        Level(prepared, options);
        // A two-tune trial must not silently calculate a different median.
        BlendOptions blend = options.Blend;
        if (options.MedianTempo)
        {
            double? median = Blend.MedianTempo(prepared);
            foreach (Clip clip in prepared)
                Blend.SetSpeed(clip, blend, median);
            blend = blend with { Tempo = MixTempo.Kept };
        }
        string?[] keys = [.. prepared.Select(MusicKey.OfClip)];
        double Seconds(Clip c) => Math.Min(End(c) - c.In, (c.MaxSeconds ?? options.MostSeconds) is > 0 and int n ? n : c.Length);
        // Compare tune activity within this selection. A silent or unmeasured
        // passage must never become an ideal high-energy match by default.
        double?[] activity = options.Energy is null ? [] : [.. prepared.Select(c => EnergyGoal.Activity(c, c.In + Seconds(c)))];
        double low = activity.Min() ?? 0, span = (activity.Max() ?? 0) - low;
        double Profile(int position, int tune)
        {
            if (span < 0.01 || options.Energy is not { } goal) return 0;
            if (activity[tune] is not double measured) return 16;
            double miss = (measured - low) / span - goal.At((double)position / (count - 1));
            return 65 * miss * miss;
        }
        var costs = new Dictionary<(int, int), double>();
        // Repetition costs more than every other improvement together. Keep
        // working by slot so distinct copies of a SID can have different trims.
        double RepeatCost(int i, int j) => Repeated(prepared[i], prepared[j]) ? count * 1000.0 : 0;
        double Exact(int i, int j)
        {
            if (costs.TryGetValue((i, j), out double cost)) return cost;
            Clip a = prepared[i], b = prepared[j];
            // Metadata alone still permits the original tempo/key ranking.
            if (a.Length <= 0 || b.Length <= 0)
            {
                double gap = a.Bpm is double ta && b.Bpm is double tb ? Math.Abs(Math.Log2(Beats.Fold(ta / tb))) / Math.Log2(1.1) : 1;
                return RepeatCost(i, j) + gap + (MusicKey.Distance(keys[i], keys[j]) ?? 10) * 0.1;
            }
            var (clips, _) = Build([a, b], [End(a), End(b)], options.MostSeconds, blend);
            var pair = Blend.Transitions(new Mix { Clips = clips })[0];
            double score = Rate(pair, options, explain: false).Score;
            // Keep fine distinctions between otherwise equal ratings.
            double tempo = a.Bpm is double x && b.Bpm is double y ? Math.Abs(Math.Log2(Beats.Fold(x / y))) : 1;
            return costs[(i, j)] = RepeatCost(i, j) + (pair.HasIssue ? 100 : 0) + 100 - score + tempo;
        }

        // For short setlists solve the directed path exactly. Memoization avoids
        // testing permutations, even with repeated tunes or interspersed pins.
        if (count <= 12)
        {
            var memo = new Dictionary<(int, int), (double Value, int Next)>();
            (double Value, int Next) Solve(int used, int from, int at)
            {
                cancel.ThrowIfCancellationRequested();
                if (at == count) return (0, -1);
                if (memo.TryGetValue((used, from), out var best)) return best;
                best = (double.PositiveInfinity, -1);
                for (int i = 1; i < count; i++)
                {
                    if ((used & (1 << i)) != 0 || (tunes[at].Pinned || tunes[i].Pinned) && i != at) continue;
                    double value = Exact(from, i) + Profile(at, i) + Solve(used | (1 << i), i, at + 1).Value;
                    if (value < best.Value - 1e-8) best = (value, i);
                }
                return memo[(used, from)] = best;
            }
            List<Clip> result = [tunes[0]];
            int used = 1, from = 0;
            while (result.Count < count)
            {
                from = Solve(used, from, result.Count).Next;
                result.Add(tunes[from]);
                used |= 1 << from;
            }
            return result;
        }

        // For a large collection, shortlist candidates using only precomputed
        // features. Build and verify actual fades for the best few at each step.
        string?[] names = [.. keys.Distinct()];
        int[] keyIndex = [.. keys.Select(k => Array.IndexOf(names, k))];
        var harmony = new double[names.Length, names.Length];
        for (int i = 0; i < names.Length; i++)
            for (int j = 0; j < names.Length; j++)
                harmony[i, j] = MusicKey.Distance(names[i], names[j]) is int d ? 2 * d : 24;
        double?[] levels = [.. prepared.Select(Volume)];
        double[] seconds = [.. prepared.Select(Seconds)];
        (double Down, double Up)[] limits = [.. prepared.Select(c => c.TempoLimits(options.MaxTempoPercent))];
        double Rough(int i, int j)
        {
            double cost = RepeatCost(i, j) + harmony[keyIndex[i], keyIndex[j]];
            cost += Math.Min(30, 2 * Math.Abs((levels[i] - levels[j]) ?? 0));
            double room = Math.Min(seconds[i], seconds[j]) / 2;
            if (prepared[i].Bpm is not double a || prepared[j].Bpm is not double b)
                return cost + (room < 0.5 ? 190 : 160);
            double folded = Beats.Fold(a / b);
            double bar = 240 / a * Math.Max(1, folded);
            if (room < bar) cost += 190;
            else if (folded * (1 - limits[i].Down) > 1 + limits[j].Up + 1e-9 ||
                     (1 - limits[j].Down) / folded > 1 + limits[i].Up + 1e-9) cost += 160;
            else cost += 30 * Math.Clamp(1 - room / (bar * (prepared[j].Transition?.Bars ?? options.Bars)), 0, 1);
            return cost + 85 * Math.Abs(Math.Log2(folded));
        }

        int[] order = [.. Enumerable.Range(0, count)];
        var left = order.Skip(1).Where(i => !tunes[i].Pinned).ToList();
        for (int i = 1; i < count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (tunes[i].Pinned) continue;
            bool pinAfter = i < count - 1 && tunes[i + 1].Pinned;
            double Predicted(int t) => Profile(i, t) + Rough(order[i - 1], t) + (pinAfter ? Rough(t, i + 1) : 0);
            double Actual(int t) => Profile(i, t) + Exact(order[i - 1], t) + (pinAfter ? Exact(t, i + 1) : 0);
            int next = left.OrderBy(Predicted).Take(5).MinBy(Actual);
            left.Remove(next);
            order[i] = next;
        }
        // Exchange slots, including across pins. Validate each improvement on
        // the affected real transitions before changing the order.
        double Edges(int i, int j, Func<int, int, double> cost) => cost(order[i - 1], order[i])
            + cost(order[i], order[i + 1]) + (i + 1 == j ? 0 : cost(order[j - 1], order[j]))
            + (j + 1 < count ? cost(order[j], order[j + 1]) : 0)
            + Profile(i, order[i]) + Profile(j, order[j]);
        Func<int, int, double> rough = Rough, exact = Exact;
        for (int i = 1; i < count; i++)
            for (int j = i + 1; j < count; j++)
            {
                cancel.ThrowIfCancellationRequested();
                if (tunes[i].Pinned || tunes[j].Pinned) continue;
                double before = Edges(i, j, rough);
                (order[i], order[j]) = (order[j], order[i]);
                bool promising = Edges(i, j, rough) < before - 1e-8;
                double candidate = promising ? Edges(i, j, exact) : 0;
                (order[i], order[j]) = (order[j], order[i]);
                if (promising && candidate < Edges(i, j, exact) - 1e-8)
                    (order[i], order[j]) = (order[j], order[i]);
            }
        return [.. order.Select(i => tunes[i])];
    }
}
