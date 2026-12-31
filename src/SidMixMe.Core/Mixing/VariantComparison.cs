namespace SidMixMe.Mixing;

/// <summary>A portable transition recipe. Resolve it again on apply, since a previous
/// operation in the dialog may have moved or replaced either neighbour.</summary>
internal sealed record VariantEdge(string From, string To, string Label, TransitionSettings Recipe, bool Changed)
{
    public override string ToString() => (Changed ? "• " : "") + Label;

    internal string? Apply(Mix target)
    {
        Clip? a = target.Clips.Find(c => c.Id == From), b = target.Clips.Find(c => c.Id == To);
        if (a is null || b is null) return null;
        var options = target.Options?.Blend ?? new BlendOptions();
        return Blend.Edit(target, a, b, Recipe, options with { Tempo = MixTempo.Kept });
    }
}

internal sealed record VariantComparison(int Added, int Removed, int Moved, int TempoChanges,
    int DifferentEdges, VariantEdge[] Choices, string[] Details)
{
    private static bool SameTune(Clip a, Clip b) => a.Song == b.Song &&
        (a.Md5 is { Length: > 0 } && b.Md5 is { Length: > 0 } ? a.Md5 == b.Md5 : a.File == b.File);

    private static TransitionSettings Recipe(Clip a, Clip b, AutoMixOptions? defaults) =>
        b.Transition ?? b.FadeIn?.Automatic ?? new(b.FadeIn?.Timed?.Bars ?? defaults?.Bars ?? 8,
            TransitionShape.Mixer, b.FadeIn?.Timed is null ? TransitionTempo.Match : TransitionTempo.Keep,
            b.FadeIn is { } mark ? !mark.KeepBass : defaults?.SwapBass ?? true, a.FadeOut?.From, b.FadeIn?.From);

    internal static VariantComparison Between(Mix current, Mix variant)
    {
        var before = current.Clips.OrderBy(c => c.Start).ToList();
        var after = variant.Clips.OrderBy(c => c.Start).ToList();
        var used = new HashSet<Clip>();
        var frozen = Blend.Protected(current);
        static string Tempo(Clip c)
        {
            if (c.Bpm is null) return $"{c.Speed * 100:0.#}%";
            var map = new TimeMap(c.Speed, c.Tempo);
            double At(double at) => (Beats.Tempo(c, at) ?? c.Bpm.Value) * map.TempoAt(at);
            return c.Tempo.IsEmpty ? $"{At(c.In):0.#} BPM" : $"{At(c.In):0.#}…{At(c.Out):0.#} BPM";
        }
        List<string> details = [];
        List<VariantEdge> choices = [];
        int moved = 0, tempos = 0, sameEdges = 0;
        Clip? previous = null;
        for (int i = 0; i < after.Count; i++)
        {
            Clip incoming = after[i];
            bool Eligible(Clip c) => !used.Contains(c) && SameTune(c, incoming);
            Clip? match = before.Find(c => c.Id == incoming.Id && Eligible(c)) ??
                before.Find(c => c.SourceId != null && c.SourceId == incoming.SourceId && Eligible(c));
            // Never guess which of several copies should receive an edit.
            if (match is null && before.Where(Eligible).Take(2).ToArray() is [var unique]) match = unique;
            if (match is not null)
            {
                used.Add(match);
                int pos = before.IndexOf(match);
                if (pos != i)
                {
                    moved++;
                    details.Add($"{incoming.Title}  ·  position {pos + 1} → {i + 1}");
                }
                if (match.Speed != incoming.Speed || match.Bpm != incoming.Bpm ||
                    !match.Tempo.Points.SequenceEqual(incoming.Tempo.Points))
                {
                    tempos++;
                    details.Add($"{incoming.Title}  ·  {Tempo(match)} → {Tempo(incoming)}" +
                        (!match.Tempo.Points.SequenceEqual(incoming.Tempo.Points) ? "  ·  curve changed" : ""));
                }
                if (previous != null && pos > 0 && before[pos - 1] == previous)
                {
                    Clip outgoing = after[i - 1];
                    var recipe = Recipe(outgoing, incoming, variant.Options);
                    bool changed = recipe != Recipe(previous, match, current.Options) ||
                        outgoing.FadeOut?.From != previous.FadeOut?.From || incoming.FadeIn?.To != match.FadeIn?.To ||
                        Math.Abs((incoming.Start - outgoing.Start) - (match.Start - previous.Start)) > 1e-6;
                    if (!changed) sameEdges++;
                    if (!frozen.Contains(previous) && !frozen.Contains(match) &&
                        (incoming.Transition != null || incoming.FadeIn != null && outgoing.FadeOut != null))
                        choices.Add(new(previous.Id, match.Id, $"{i}  {outgoing.Title} → {incoming.Title} · {recipe.Shape} · {recipe.Bars} bars", recipe, changed));
                }
            }
            else details.Add($"+  {incoming.Title}  ·  song {incoming.Song}");
            previous = match;
        }
        foreach (var clip in before.Where(c => !used.Contains(c)))
            details.Add($"−  {clip.Title}  ·  song {clip.Song}");
        return new(after.Count - used.Count, before.Count - used.Count, moved, tempos,
            Math.Max(0, Math.Max(before.Count, after.Count) - 1 - sameEdges), [.. choices], [.. details]);
    }
}
