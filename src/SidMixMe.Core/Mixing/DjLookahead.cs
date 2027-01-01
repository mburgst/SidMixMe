namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    // One planning pass only. A link is present only if both ends are
    // automatic. Never carry the projections into the saved arrangement.
    internal static BlendOptions WithSequence(IReadOnlyList<Clip> order, BlendOptions options)
    {
        var exits = new Dictionary<string, Match[]>();
        var styles = Sequence(order, options, exits);
        return options with { Route = styles, Exits = exits };
    }

    private static bool Automatic(Clip clip) => !clip.Locked && !clip.LockTransition && clip.Transition == null &&
        !clip.SpeedByHand && clip.Tempo.IsEmpty && clip.FadeIn?.Dj?.Locks == null;

    // Keep a few distinct musical exits instead of comparing every possible
    // A/B performance against every B/C performance. Include the latest safe
    // exit for each length so a long intro cannot crowd out a short tune.
    private static Match[] Shortlist(Match best, List<Match> matches)
    {
        var room = matches.GroupBy(m => m.Bars)
            .Select(g => g.MaxBy(m => (m.Leave, m.Merit))!);
        return [.. Blend.Sections(best, matches).Concat(room).Distinct()];
    }

    private static double Swing(Clip c, BlendMark mark)
    {
        if (mark.Tempo is not { } movement) return 0;
        return Math.Log2(c.Tempo.At(movement.To) / c.Tempo.At(movement.From));
    }

    internal static double MiddleCost(Clip middle, BlendMark entry, double bassIn, double rise,
        double exit, double end, double bassOut, double fall, int guide)
    {
        if (middle.Analysis is not { Patterns: { } grid, Bpm: > 0 } analysis) return 0;
        double period = 240 / analysis.Bpm.Value;
        double space = (exit - entry.To) / period;
        if (space < -0.001) return 4;
        double extent = (end - entry.From) / period;
        double desired = Math.Min(4, extent / 3);
        double room = Math.Clamp(space / Math.Max(0.25, desired), 0, 1);
        double cost = (1 - room) * 1.15;
        // The middle tune needs a sustained bass phrase, not two exchanges
        // almost back-to-back. Count room in its own bars even at double time.
        double bass = (exit + bassOut * (end - exit) - entry.From - bassIn * (entry.To - entry.From)) / period;
        cost += Math.Clamp((4 - bass) / 4, 0, 1) * 0.9;
        if (rise * fall < 0)
            cost += Math.Min(1, 6 * Math.Min(Math.Abs(rise), Math.Abs(fall))) *
                Math.Clamp(1 - space / 8, 0, 1);
        // Prefer room with an audible lead over exposing an empty breakdown.
        if (space < 8 && guide > 0 && guide <= grid.Voices)
        {
            int first = Math.Max(0, (int)Math.Ceiling((entry.To - analysis.FirstBeat) / period - 1e-6));
            int last = Math.Min(grid.Pulse.Length, (int)Math.Floor((exit - analysis.FirstBeat) / period + 1e-6));
            int active = 0;
            for (int i = first; i < last && active < 2; i++)
                if (grid.Cell(i, guide).Notes != 0) active++;
            cost += 0.18 * (2 - active);
        }
        return cost;
    }

    // Score A → B with the best compatible B → C. When B → C is actually
    // drawn, replace the forecast by B's real incoming and outgoing curves.
    // The local audio score and all normal handover guards remain in force.
    internal static double Lookahead(Clip left, Clip right, BlendOptions options, DjTrial trial)
    {
        if (options.Exits is not { } links || !links.ContainsKey(left.Id) ||
            left.FadeOut is not { } outgoing || right.FadeIn is not { } incoming) return 0;
        double cost = 0;
        if (left.FadeIn is { Dj: { } prior } start)
            cost = MiddleCost(left, start, prior.BassAt ?? 0.5, Swing(left, start),
                outgoing.From, outgoing.To, trial.Swap, Swing(left, outgoing), prior.Guide);
        if (!links.TryGetValue(right.Id, out var exits)) return cost;
        double best = double.PositiveInfinity;
        double direction = Swing(right, incoming);
        foreach (var exit in exits)
        {
            double fall = Math.Log2(Beats.Fold(exit.InBpm / exit.OutBpm));
            double penalty = MiddleCost(right, incoming, trial.Swap, direction, exit.Leave,
                exit.Leave + 240 * exit.Bars / exit.OutBpm, 0.5, fall, trial.Guide);
            best = Math.Min(best, penalty + 0.40 * (exits[0].Merit - exit.Merit));
        }
        return cost + best;
    }
}
