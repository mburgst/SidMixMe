using SidMixMe.Audio;

namespace SidMixMe.Mixing;

public static partial class Blend
{
    // Resetting a whole project touches each boundary twice. Reuse the
    // neighbours, anchors and lane end times while the order stays stable.
    private sealed class TempoSweep(Mix mix)
    {
        private List<Clip> _order = [];
        private readonly Dictionary<Clip, int> _positions = [];
        private HashSet<Clip> _anchors = [];
        private readonly Dictionary<Clip, (double Start, double End)> _ends = [];
        private bool _dirty = true;
        private void Update()
        {
            if (!_dirty) return;
            _order = InOrder(mix);
            _positions.Clear();
            for (int i = 0; i < _order.Count; i++) _positions.Add(_order[i], i);
            _anchors = Protected(mix);
            _dirty = false;
        }

        public HashSet<Clip> Anchors { get { Update(); return _anchors; } }

        public Clip? Neighbour(Clip c, int direction)
        {
            Update();
            int index = _positions[c] + direction;
            return (uint)index < _order.Count ? _order[index] : null;
        }

        // Adjacent decks with the same start stay together. Stop exactly
        // at the next lock. Apply moves in the same floating-point order
        // as a sequence of individual edits, including at sample boundaries.
        public void MoveTail(Clip clip, double moved, HashSet<Clip> anchors)
        {
            if (moved == 0) return;
            Update();
            int i = _positions[clip] + 1;
            for (; i < _order.Count; i++)
            {
                Clip c = _order[i];
                if (c.Start <= clip.Start) continue;
                if (anchors.Contains(c))
                {
                    if (c.Start <= _order[i - 1].Start) _dirty = true;
                    break;
                }
                c.Start = Math.Max(clip.Start, c.Start + moved);
                if (c.Start <= _order[i - 1].Start) _dirty = true;
            }
        }

        public bool PlacePair(Clip a, Clip b, double wasStart, double moved, double stop)
        {
            // The order still describes the arrangement *before* Draw.
            int index = _positions[b];
            int from = index + 1;
            while (from < _order.Count && _order[from].Start == wasStart) from++;
            int to = from;
            while (to < _order.Count && _order[to].Start < stop) to++;
            if (from < to && _order[to - 1].Start + moved >= stop) return false;
            if (moved != 0)
                for (int i = from; i < to; i++)
                {
                    Clip c = _order[i];
                    c.Start = Math.Max(0, c.Start + moved);
                    if (c.Start <= _order[i - 1].Start) _dirty = true;
                }
            // A cue or a clamped move can change neighbours. In that case
            // sort by actual positions again, preserving equal-start ties.
            if (b.Start <= a.Start || index + 1 < _order.Count && b.Start >= _order[index + 1].Start)
                _dirty = true;
            _ends.Remove(a);
            _ends.Remove(b);
            b.Lane = Lane(b);
            return true;
        }

        private int Lane(Clip clip)
        {
            double end = MixPlan.EndOf(clip);
            bool Free(int lane)
            {
                foreach (var other in mix.Clips)
                {
                    if (other == clip || other.Lane != lane || other.Start >= end) continue;
                    if (!_ends.TryGetValue(other, out var saved) || saved.Start != other.Start)
                        _ends[other] = saved = (other.Start, MixPlan.EndOf(other));
                    if (saved.End > clip.Start) return false;
                }
                return true;
            }
            int lane = clip.Lane;
            if (!Free(lane))
                for (lane = 0; !Free(lane); lane++) { }
            return lane;
        }
    }

    internal static void ResetGroup(Mix mix, IReadOnlyList<Clip> clips, BlendOptions options,
        CancellationToken cancel, Action<double>? progress = null)
    {
        var order = InOrder(mix);
        var selected = clips.ToHashSet();
        var anchors = Protected(mix);
        var editable = order.Where(c => selected.Contains(c) && !anchors.Contains(c)).ToList();
        var sweep = new TempoSweep(mix);
        int total = Math.Max(1, editable.Count * 2), current = 0;
        void Step()
        {
            cancel.ThrowIfCancellationRequested();
            if (++current % Math.Max(1, total / 100) == 0) progress?.Invoke((double)current / total);
        }
        foreach (Clip clip in editable)
        {
            Step();
            double end = MixPlan.EndOf(clip);
            clip.Speed = 1;
            clip.SpeedByHand = clip.SpeedFromLeader = false;
            SetDrift(clip, 1);
            sweep.MoveTail(clip, MixPlan.EndOf(clip) - end, anchors);
        }
        foreach (Clip clip in editable)
        {
            Step();
            if (clip.FadeIn != null && sweep.Neighbour(clip, -1) is { FadeOut: not null } before)
                DrawPair(mix, before, clip, options with { Bars = BarsOf(before, options), Tempo = MixTempo.Kept }, sweep);
            if (clip.FadeOut != null && sweep.Neighbour(clip, 1) is { FadeIn: not null } after)
                DrawPair(mix, clip, after, options with { Bars = BarsOf(clip, options), Tempo = MixTempo.Kept }, sweep);
        }
        cancel.ThrowIfCancellationRequested();
        DjMix.Follow(mix, options);
    }
}
