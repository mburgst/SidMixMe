using SidMixMe.Audio;

namespace SidMixMe.Mixing;

internal sealed record PairDecision(TransitionInfo Original, bool Warning, string? Block);
internal sealed record SelectedMix(Mix Draft, HashSet<int> Applied, Dictionary<int, string> Skipped);

/// <summary>One immutable input, one decision per incoming deck. The setlist can
/// supply measurements but cannot insert, relocate or replace an occurrence.</summary>
internal sealed class SelectiveMix
{
    private readonly Mix _before;
    private readonly AutoMixOptions _options;
    private readonly Dictionary<string, Clip> _measured;
    private readonly HashSet<string> _automatic;
    private readonly HashSet<string> _fixed;
    internal PairDecision[] Choices { get; }

    internal SelectiveMix(Mix before, AutoMixOptions options)
    {
        (_before, _options) = (before, options);
        var measured = before.Setlist.Select(c => c.Copy()).ToList();
        AutoMix.Level(measured, options);
        _measured = measured.ToDictionary(c => c.Id);
        _automatic = before.Decks.Where(MixUpdate.StillAutomatic).Select(c => c.Id).ToHashSet();
        _fixed = Blend.Protected(before).Select(c => c.Id).ToHashSet();
        foreach (var clip in before.Clips)
            if (clip.Sample is { } sample && (clip.Locked || clip.LockTransition || !MixUpdate.StillAutomatic(clip)))
                _fixed.Add(sample.HostId);
        string? Block(TransitionInfo edge)
        {
            foreach (var clip in new[] { edge.From, edge.To })
            {
                if (_fixed.Contains(clip.Id)) return "Protected tune, transition or DJ sample";
                if (!_automatic.Contains(clip.Id) || clip.Transition != null) return "Manual edit";
                if (clip.SourceId == null || !_measured.TryGetValue(clip.SourceId, out var source)
                    || clip.Song != source.Song || clip.Length != source.Length || clip.File != source.File ||
                    !(clip.MustPlay ?? []).SequenceEqual(source.MustPlay ?? []))
                    return "Update the changed setlist first";
            }
            return null;
        }
        Choices = [.. Blend.Transitions(before).Select(p => new PairDecision(p,
            p.HasIssue || AutoMix.Rate(p, options).Score < 45, Block(p)))];
    }

    private Clip Prepare(Clip current)
    {
        Clip copy = current.Copy(), source = _measured[current.SourceId!];
        if (source.Analysis != null && copy.Sound == source.Sound)
        {
            copy.Analysis = source.Analysis;
            if (!copy.GridByHand)
                (copy.Bpm, copy.FirstBeat, copy.Key, copy.Tuning) = (source.Bpm, source.FirstBeat, source.Key, source.Tuning);
            (copy.LevelDb, copy.SkipLeveling) = (source.LevelDb, source.SkipLeveling);
        }
        return copy;
    }

    internal SelectedMix Build(IReadOnlySet<int> selected, IReadOnlySet<int> protect, CancellationToken cancel = default)
    {
        var mix = _before.WorkingCopy();
        var decks = mix.Decks.OrderBy(c => c.Start).ToArray();
        var frozen = new HashSet<string>(_fixed);
        foreach (int i in protect)
            if (!selected.Contains(i))
            {
                frozen.Add(decks[i].Id);
                frozen.Add(decks[i + 1].Id);
            }
        int lastFixed = Array.FindLastIndex(decks, c => frozen.Contains(c.Id));
        HashSet<int> applied = [];
        Dictionary<int, string> skipped = [];
        double shift = 0;
        for (int i = 0; i < Choices.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            Clip old = decks[i], next = decks[i + 1];
            next.Start += shift;
            if (!selected.Contains(i)) continue;
            if (Choices[i].Block is { } reason) { skipped[i] = reason; continue; }
            if (frozen.Contains(old.Id) || frozen.Contains(next.Id))
            { skipped[i] = "Adjacent protection"; continue; }

            Clip a = Prepare(old), b = Prepare(next);
            if (!Blend.Redraw(a, b, _options.Blend) || b.Start < a.Start)
            { skipped[i] = "No room for this fade"; continue; }
            double delta = MixPlan.EndOf(b) - MixPlan.EndOf(next);
            if (i < lastFixed && Math.Abs(delta) > 1e-6)
            { skipped[i] = "Would shift a protected boundary"; continue; }
            if (i >= lastFixed) shift += delta;
            (decks[i], decks[i + 1]) = (a, b);
            applied.Add(i);
        }
        foreach (int i in protect) decks[i + 1].LockTransition = true;
        var index = decks.ToDictionary(c => c.Id);
        for (int i = 0; i < mix.Clips.Count; i++)
            if (index.TryGetValue(mix.Clips[i].Id, out var deck)) mix.Clips[i] = deck;
        foreach (var clip in decks)
            if (_automatic.Contains(clip.Id) && !_fixed.Contains(clip.Id)) MixUpdate.MarkBuilt(clip);
        if (applied.Count > 0)
        {
            int count = mix.Clips.Count;
            DjMix.Follow(mix, _options.Blend);
            if (mix.Clips.Count != count)
                throw new InvalidOperationException("The selected fade would displace a DJ sample. Shorten it or choose another pair.");
        }
        return new(mix, applied, skipped);
    }
}

public static partial class Blend
{
    internal static bool Redraw(Clip old, Clip next, BlendOptions options)
    {
        TakeBack(old, next);
        return Draw(old, next, options with { Tempo = MixTempo.Kept }) != null;
    }
}
