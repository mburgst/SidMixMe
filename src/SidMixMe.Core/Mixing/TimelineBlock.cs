using SidMixMe.Audio;

namespace SidMixMe.Mixing;

/// <summary>A selection in playback order. All translations are relative to the original
/// positions so that drags cannot accumulate rounding errors or compress a crossfade.</summary>
internal sealed class TimelineBlock
{
    private readonly (Clip Clip, double Start, int Lane)[] _positions;
    private readonly (Clip From, Clip To, string Context)[] _reviews;
    private readonly HashSet<Clip> _members;
    public readonly bool Protected;
    public int Count => _positions.Length;

    public TimelineBlock(Mix mix, IEnumerable<Clip> selected)
    {
        _members = selected.ToHashSet();
        _positions = [.. mix.Clips.Where(_members.Contains).OrderBy(c => c.Start).Select(c => (c, c.Start, c.Lane))];
        var locked = Blend.Protected(mix);
        Protected = _members.Overlaps(locked);
        _reviews = mix.ReviewedTransitions is null ? [] :
            [.. Blend.Transitions(mix).Where(p => _members.Contains(p.From) && _members.Contains(p.To) &&
                TransitionReview.Approved(mix, p)).Select(p => (p.From, p.To, TransitionReview.Surroundings(mix, p)))];
    }

    public void Translate(double seconds, int lanes)
    {
        if (Count == 0 || Protected) return;
        seconds = Math.Max(seconds, -_positions[0].Start);
        lanes = Math.Max(lanes, -_positions.Min(p => p.Lane));
        foreach (var (clip, start, lane) in _positions)
            (clip.Start, clip.Lane) = (start + seconds, lane + lanes);
    }

    // Only carry an approval across if the two original neighbours still form a pair.
    public void KeepReviews(Mix mix, Dictionary<Clip, Clip>? copies = null)
    {
        if (_reviews.Length == 0) return;
        var pairs = Blend.Transitions(mix).ToDictionary(p => (p.From, p.To));
        foreach (var (from, to, context) in _reviews)
        {
            var key = copies is null ? (from, to) : (copies[from], copies[to]);
            if (pairs.TryGetValue(key, out var pair) && TransitionReview.Surroundings(mix, pair) == context)
                TransitionReview.Set(mix, pair, true);
        }
    }

    public Clip[] Duplicate(Mix mix)
    {
        if (Count == 0) return [];
        double delta = AutoMix.Duration(mix.Clips) - _positions[0].Start;
        Dictionary<Clip, Clip> copies = [];
        var previous = new Dictionary<Clip, Clip?>();
        Clip? prior = null;
        foreach (var clip in mix.Clips.OrderBy(c => c.Start))
        {
            previous[clip] = prior;
            prior = clip;
        }
        var ids = new Dictionary<string, string>();
        foreach (var (clip, start, _) in _positions)
        {
            var clone = clip.Copy();
            if (previous[clip] is not { } neighbour || !_members.Contains(neighbour))
            {
                clone.LockTransition = false;
                clone.Transition = null;
            }
            clone.Id = ids[clip.Id] = Guid.NewGuid().ToString("N");
            clone.Start = start + delta;
            // These are timeline-only copies. Reconciliation would otherwise
            // place each one beside its original as if it were a split tune.
            clone.SourceId = null;
            clone.BuiltStart = null;
            clone.BuiltStamp = null;
            copies[clip] = clone;
            mix.Clips.Add(clone);
        }
        foreach (var marker in mix.Markers.ToArray())
            if (marker.Anchor is { } anchor && ids.TryGetValue(anchor.ClipId, out var next))
                mix.Markers.Add(marker with { Anchor = anchor with { ClipId = next } });
        mix.FollowMarkers();
        KeepReviews(mix, copies);
        return [.. _positions.Select(p => copies[p.Clip])];
    }

    public bool Contiguous(Mix mix)
    {
        var order = mix.Clips.OrderBy(c => c.Start).SkipWhile(c => !_members.Contains(c));
        return Count > 0 && order.TakeWhile(_members.Contains).Count() == Count;
    }

    public void Remove(Mix mix, bool closeGap)
    {
        if (Count == 0 || Protected || closeGap && !Contiguous(mix)) return;
        var ordered = mix.Clips.OrderBy(c => c.Start).ToArray();
        var locked = Blend.Protected(mix);
        mix.Clips.RemoveAll(_members.Contains);
        mix.FollowMarkers(); // Keep markers from deleted tunes as absolute positions.
        if (!closeGap) return;
        int first = Array.IndexOf(ordered, _positions[0].Clip);
        Clip[] following = [.. ordered.Skip(first + Count).TakeWhile(c => !locked.Contains(c))];
        if (following.Length == 0) return;
        double left = ordered.Take(first).Select(MixPlan.EndOf).DefaultIfEmpty(0).Max();
        double gap = following[0].Start - left;
        if (gap <= 0) return;
        var tail = new TimelineBlock(mix, following);
        tail.Translate(-gap, 0);
        tail.KeepReviews(mix);
        mix.FollowMarkers();
    }
}
