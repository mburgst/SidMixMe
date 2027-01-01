using SidMixMe.Audio;

namespace SidMixMe.Mixing;

internal enum TempoAnchor { Start, End, Handover }

// All positions are relative to the unchanged timeline. Moving the same
// handle back and forth must never accumulate translations or rounding.
internal sealed class TempoPlacement
{
    internal sealed record Plan(double Start, double End, double Shift, double? LeftGap, double? RightGap,
        IReadOnlyList<(Clip Sample, double Start)> Inserts, string? Error);

    private readonly Mix _source;
    private readonly Clip _clip;
    private readonly TimeMap _original;
    private readonly HashSet<Clip> _following;
    private readonly Clip[] _inserts;
    private readonly bool _locked, _tailLocked;
    private readonly double _earliest, _oldEnd;
    private readonly double? _previousEnd;

    internal Clip? Previous { get; }
    internal Clip? Next { get; }
    internal double? Handover { get; }
    internal double? LeftGap => _clip.Start - _previousEnd;
    internal double? RightGap => Next?.Start - _oldEnd;

    internal TempoPlacement(Mix mix, Clip clip)
    {
        _source = mix;
        _clip = clip;
        _original = new(clip.Speed, clip.Tempo);
        _oldEnd = MixPlan.EndOf(clip);
        var decks = mix.Decks.OrderBy(c => c.Start).ToList();
        int slot = decks.IndexOf(clip);
        if (slot < 0) throw new ArgumentException("Choose a timeline tune.", nameof(clip));
        Previous = slot > 0 ? decks[slot - 1] : null;
        Next = decks.ElementAtOrDefault(slot + 1);
        _previousEnd = Previous is null ? null : MixPlan.EndOf(Previous);
        _following = decks.Skip(slot + 1).ToHashSet();
        var laterIds = _following.Select(c => c.Id).ToHashSet();
        _following.UnionWith(mix.Clips.Where(c => c.Sample is { } s && laterIds.Contains(s.HostId)));
        _inserts = [.. mix.Clips.Where(c => c.Sample?.HostId == clip.Id)];
        var frozen = Blend.Protected(mix);
        _locked = clip.ProtectTempo || frozen.Contains(clip);
        _tailLocked = _following.Any(c => c.Locked || c.LockTransition || frozen.Contains(c));
        _earliest = _following.Select(c => c.Start).DefaultIfEmpty().Min();

        // Hold the outgoing fade's first note, or the note under the
        // next deck's entry. A final tune can hold its incoming fade end.
        double? mark = clip.FadeOut?.From;
        if (!mark.HasValue && Next != null && Next.Start > clip.Start && Next.Start < _oldEnd)
            mark = _original.ToArranged(_original.ToHeard(clip.In) + Next.Start - clip.Start);
        mark ??= clip.FadeIn?.To;
        Handover = mark > clip.In && mark < clip.Out ? mark : null;
    }

    internal Plan Prepare(Clip draft, TempoAnchor hold, bool ripple)
    {
        var time = new TimeMap(draft.Speed, draft.Tempo);
        double Change(double at) => _original.ToHeard(at) - _original.ToHeard(_clip.In)
            - (time.ToHeard(at) - time.ToHeard(_clip.In));
        double start = _clip.Start + (hold switch
        {
            TempoAnchor.End => Change(_clip.Out),
            TempoAnchor.Handover when Handover.HasValue => Change(Handover.Value),
            _ => 0
        });
        double end = start + (time.ToHeard(_clip.Out) - time.ToHeard(_clip.In));
        double shift = ripple && Next != null && hold == TempoAnchor.Start ? end - _oldEnd : 0;
        if (Math.Abs(shift) < 1e-8) shift = 0;
        string? error = _locked ? "The selected tune is protected." :
            hold == TempoAnchor.Handover && !Handover.HasValue ? "There is no handover to hold." :
            start < -1e-8 || shift != 0 && _earliest + shift < 0 ? "This would move audio before zero." :
            start < Previous?.Start || start > Next?.Start + shift ? "This would reorder the tunes." :
            shift != 0 && _tailLocked ? "A later tune, transition or sample is locked." : null;
        List<(Clip, double)> inserts = [];
        foreach (var sample in _inserts)
        {
            // Keep the offset of a hand-placed layer from its original host beat.
            double from = sample.Start + (start - _clip.Start) - Change(sample.Sample!.At);
            if (Math.Abs(from - sample.Start) < 1e-8) continue;
            if (sample.Locked || sample.LockTransition) error ??= "A linked sample is locked.";
            if (from < -1e-8) error ??= "A linked sample would move before zero.";
            inserts.Add((sample, Math.Max(0, from)));
        }
        return new(Math.Max(0, start), end, shift, start - _previousEnd, Next?.Start + shift - end, inserts, error);
    }

    private static void Place(Clip c, double start)
    {
        if (c.BuiltStart == c.Start) c.BuiltStart = start;
        c.Start = start;
    }

    internal Mix Preview(Clip draft, Plan plan)
    {
        if (plan.Error != null) throw new InvalidOperationException(plan.Error);
        var inserts = plan.Inserts.ToDictionary(p => p.Sample, p => p.Start);
        Clip Placed(Clip c)
        {
            bool follows = plan.Shift != 0 && _following.Contains(c);
            if (c != _clip && !follows && !inserts.ContainsKey(c)) return c;
            Clip copy = (c == _clip ? draft : c).Copy();
            Place(copy, c == _clip ? plan.Start : follows ? c.Start + plan.Shift : inserts[c]);
            return copy;
        }
        return new Mix { Clips = [.. _source.Clips.Select(Placed)], Gain = _source.Gain };
    }

    internal void Apply(Clip draft, Plan plan)
    {
        if (plan.Error != null) throw new InvalidOperationException(plan.Error);
        var tail = plan.Shift == 0 ? null : new TimelineBlock(_source, _following);
        _clip.Tempo = draft.Tempo.Copy();
        _clip.FadeIn = draft.FadeIn;
        _clip.FadeOut = draft.FadeOut;
        Place(_clip, plan.Start);
        foreach (var (sample, start) in plan.Inserts) Place(sample, start);
        if (tail == null) return;
        foreach (var c in _following) Place(c, c.Start + plan.Shift);
        tail.KeepReviews(_source);
    }
}
