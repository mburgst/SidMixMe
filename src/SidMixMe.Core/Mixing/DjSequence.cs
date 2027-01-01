namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    internal static readonly string[] Styles = [Groove, Bass, Calls, Bridge, Break, Mash, BlendKeys, Cuts];

    internal static string Purpose(string style) => style switch
    {
        Groove => "Carry the outgoing rhythm under the new tune.",
        Bass => "Bring in the incoming bass on an early downbeat.",
        Calls => "Fit short answers into pauses in the new melody.",
        Bridge => "Use the old drums to bridge the change of tune.",
        Break => "Thin out the groove before the next downbeat.",
        Mash => "Layer pitched parts of both tunes when their notes agree.",
        Cuts => "Use short gated drum fills before the exit.",
        BlendKeys => "Give compatible pitches a longer handover.",
        _ => "Score available styles using rhythm, voices and local harmony."
    };

    private static double Strength(string name) => name switch
    {
        Break => 0.1, BlendKeys => 0.3, Groove => 0.45, Calls => 0.6,
        Bass => 0.7, Bridge => 0.75, Mash => 0.92, Cuts => 1, _ => 0.5
    };

    private static double Bias(DjMode mode, string name) => mode switch
    {
        DjMode.Classic when name is BlendKeys or Groove or Break => 0.4,
        DjMode.Classic when name is Cuts or Mash or Calls => -0.5,
        DjMode.Creative when name is Cuts or Mash or Calls => 0.31,
        _ => 0
    };

    internal static IEnumerable<DjTrial> Ranked(Clip old, Clip next, BlendOptions options, Match match)
    {
        IEnumerable<DjTrial> variants = Variants(old, next, match, options.SwapBass);
        if (options.Style is { } style)
            return variants.Where(v => v.Style == style && (style != Bass || options.SwapBass));
        string? hint = options.Route?.GetValueOrDefault(next.Id);
        return variants.Where(t => t.Style != Bass || options.SwapBass).Select(trial =>
        {
            trial.Score += Bias(options.Mode, trial.Style);
            if (trial.Style == hint) trial.Score += 0.32;
            return trial;
        }).OrderByDescending(t => t.Score);
    }

    private sealed record Step(string? Style, string? Prior, string Id, double Value, Step? Previous);

    // Score the entire chain before the expensive auditions. Only the preceding
    // two styles affect a continuation. Merge states with identical histories,
    // preserving the best path. At eight styles this bounds the width at 64.
    internal static Dictionary<string, string> Sequence(IReadOnlyList<Clip> order, BlendOptions options,
        Dictionary<string, Match[]>? exits = null)
    {
        Dictionary<string, string> result = [];
        Step[] paths = [new(null, null, "", 0, null)];
        for (int i = 1; i < order.Count; i++)
        {
            options.Cancel.ThrowIfCancellationRequested();
            Clip a = order[i - 1], b = order[i];
            List<Match>? offers = exits != null && options.Style == null && !options.KeepCurves &&
                options.Review == null && Automatic(a) && Automatic(b) &&
                (i + 1 >= order.Count || !order[i + 1].LockTransition && order[i + 1].FadeIn?.Dj?.Locks == null) ? [] : null;
            if (a.Locked || b.Locked || b.LockTransition || b.Transition != null ||
                !Measured(a) || !Measured(b) || FindPhrases(a, b, options, offers) is not { } pair)
            {
                var best = paths.MaxBy(p => p.Value)!;
                paths = [new(b.FadeIn?.Dj?.Style, best.Style, b.Id, best.Value, best)];
                continue;
            }

            var choices = Variants(a, b, pair, options.SwapBass).Where(t => options.SwapBass || t.Style != Bass).ToArray();
            if (choices.Length == 0) continue;
            if (offers != null) exits![a.Id] = Shortlist(pair, offers);
            double left = EnergyGoal.Activity(a, a.Out) ?? 0.5;
            double right = EnergyGoal.Activity(b, b.Out) ?? left;
            double goal = options.Energy?.At(i / (double)order.Count) ??
                Math.Clamp((left + right) * 0.5 + (right - left) * 0.45, 0, 1);
            var next = new Dictionary<(string, string?), Step>();
            foreach (var choice in choices)
            {
                string name = choice.Style;
                double baseScore = choice.Score + Bias(options.Mode, name) -
                    Math.Abs(Strength(name) - goal) * (options.Energy == null ? 0.38 : 0.85);
                foreach (var prefix in paths)
                {
                    double score = prefix.Value + baseScore;
                    if (prefix.Style == name) score -= 0.95;
                    if (prefix.Prior == name) score -= 0.42;
                    if (prefix.Style is Bass or Mash && name is Bass or Mash) score -= 0.25;
                    if (prefix.Style is Cuts or Mash && name is Cuts or Mash) score -= 0.38;
                    if (!next.TryGetValue((name, prefix.Style), out var prior) || prior.Value < score)
                        next[(name, prefix.Style)] = new(name, prefix.Style, b.Id, score, prefix);
                }
            }
            paths = [.. next.Values];
        }
        for (var hop = paths.MaxBy(p => p.Value); hop != null; hop = hop.Previous)
            if (hop.Style != null) result[hop.Id] = hop.Style;
        return result;
    }
}
