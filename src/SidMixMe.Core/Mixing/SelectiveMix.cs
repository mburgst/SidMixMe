using SidMixMe.Audio;

namespace SidMixMe.Mixing;

internal sealed record PairDecision(TransitionInfo Original, bool Warning, string? Block);
internal sealed record SelectedMix(Mix Draft, HashSet<int> Applied, Dictionary<int, string> Skipped)
{
    internal SelectedMix Detach() => this with { Draft = Draft.WorkingCopy() };
}

public sealed partial class Clip
{
    // Private preview snapshots can share envelopes. Only placement and
    // protection change here. Draw and the final accepted mix own deep copies.
    internal Clip PreviewAt(double start, bool automatic)
    {
        Clip copy = (Clip)MemberwiseClone();
        copy.Start = start;
        if (automatic) copy.BuiltStart = start;
        return copy;
    }
}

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
    // One entry per boundary. The right deck is always the original input.
    // The effect of an earlier edit on the left deck is captured by its stamp.
    // Absolute placement is deliberately excluded so suffixes can slide.
    private sealed record Fade(string? Input, bool Incoming, Clip Left, Clip Right);
    private readonly Fade?[] _cache;
    private readonly object _gate = new();
    internal int Draws { get; private set; }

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
        _cache = new Fade?[Choices.Length];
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
        => Preview(selected, protect, cancel).Detach();

    internal SelectedMix Preview(IReadOnlySet<int> selected, IReadOnlySet<int> protect, CancellationToken cancel = default)
    {
        lock (_gate) return Compute(selected, protect, cancel);
    }

    private SelectedMix Compute(IReadOnlySet<int> selected, IReadOnlySet<int> protect, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var mix = _before.WorkingCopy(preview: true);
        var decks = _before.Decks.OrderBy(c => c.Start).ToArray();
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
            if (shift != 0) decks[i + 1] = next = next.PreviewAt(next.Start + shift, _automatic.Contains(next.Id));
            if (!selected.Contains(i)) continue;
            if (Choices[i].Block is { } reason) { skipped[i] = reason; continue; }
            if (frozen.Contains(old.Id) || frozen.Contains(next.Id))
            { skipped[i] = "Adjacent protection"; continue; }

            bool incoming = applied.Contains(i - 1);
            Clip a, b;
            if (_cache[i] is { } hit && hit.Input == old.BuiltStamp && hit.Incoming == incoming)
            {
                a = hit.Left.PreviewAt(old.Start, true);
                b = hit.Right.PreviewAt(old.Start + (hit.Right.Start - hit.Left.Start), true);
            }
            else
            {
                Draws++;
                a = Prepare(old);
                b = Prepare(next);
                if (!Blend.Redraw(a, b, _options.Blend) || b.Start < a.Start)
                { skipped[i] = "No room for this fade"; continue; }
                MixUpdate.MarkBuilt(a);
                MixUpdate.MarkBuilt(b);
                _cache[i] = new(old.BuiltStamp, incoming, a, b);
            }
            double delta = MixPlan.EndOf(b) - MixPlan.EndOf(next);
            if (i < lastFixed && Math.Abs(delta) > 1e-6)
            { skipped[i] = "Would shift a protected boundary"; continue; }
            if (i >= lastFixed) shift += delta;
            (decks[i], decks[i + 1]) = (a, b);
            applied.Add(i);
        }
        foreach (int i in protect)
        {
            Clip c = decks[i + 1];
            decks[i + 1] = c.PreviewAt(c.Start, _automatic.Contains(c.Id));
            decks[i + 1].LockTransition = true;
        }
        var index = decks.ToDictionary(c => c.Id);
        for (int i = 0; i < mix.Clips.Count; i++)
            if (index.TryGetValue(mix.Clips[i].Id, out var deck)) mix.Clips[i] = deck;
        cancel.ThrowIfCancellationRequested();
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
