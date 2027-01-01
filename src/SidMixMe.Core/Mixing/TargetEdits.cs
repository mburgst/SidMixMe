using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Alternatives refer to deck positions in the proposed, already timed mix.
/// Disjoint edits compose by translating everything after their last deck.</summary>
internal sealed record TargetEdit(int Index, string Name, Clip Left, Clip? Right, double Delta, double At)
{
    internal int Last => Right == null ? Index : Index + 1;
    internal int Penalty { get; init; }
    internal bool Overlaps(TargetEdit other) => Last >= other.Index && Index <= other.Last;
    public override string ToString() => $"{Delta,6:+0.##;-0.##} s   ·   {Name}   ·   {Index + 1}. {Left.Title}";
}

internal sealed class TargetEdits
{
    private readonly Mix _mix;
    private readonly Clip[] _decks;
    internal readonly List<TargetEdit> Choices = [];
    internal double Duration { get; }

    internal TargetEdits(Mix mix, IReadOnlyList<Clip> source, CancellationToken cancel)
    {
        _mix = mix;
        _decks = [.. mix.Decks.OrderBy(c => c.Start)];
        Duration = AutoMix.Duration(mix.Clips);
        if (mix.Options is not { TargetSeconds: > 0 } options || _decks.Length == 0) return;
        double error = Duration - options.TargetSeconds;
        double cut = error > 0.05 ? error : 4;
        double extend = error < -0.05 ? -error : 4;

        var pinned = Blend.Protected(mix);
        var hosts = mix.Clips.Where(c => c.Sample != null).Select(c => c.Sample!.HostId).ToHashSet();
        var limits = source.Where(c => c.MaxSeconds != null || c.Locked).Select(c => c.Id).ToHashSet();
        int anchor = Array.FindLastIndex(_decks, c => pinned.Contains(c) || hosts.Contains(c.Id) ||
            c.Solo || c.Tracks.Any(t => t.Solo) || c.Transition != null || !MixUpdate.StillAutomatic(c));
        bool Free(Clip c) => c.SourceId != null && !limits.Contains(c.SourceId);
        void Offer(int index, string name, Clip left, double at, Clip? right = null)
        {
            Clip end = right ?? left;
            int last = right == null ? index : index + 1;
            double change = MixPlan.EndOf(end) - MixPlan.EndOf(_decks[last]);
            // Keep counter-edits. A four-second repeat and a six-second cut
            // can jointly achieve a goal that neither would reach alone.
            if (Math.Abs(change) < 0.01 || end.Out <= end.In ||
                (last + 1 < _decks.Length && end.Start > _decks[last + 1].Start + change)) return;
            if (right == null && (left.In > _decks[index].In && Refrain(left, _decks[index].In, left.In) ||
                left.Out < _decks[index].Out && Refrain(left, left.Out, _decks[index].Out))) return;
            if (right != null && (Refrain(left, left.FadeOut!.From, _decks[index].FadeOut!.From) ||
                Refrain(right, _decks[last].FadeIn?.To ?? right.In, right.FadeIn?.To ?? right.In))) return;
            // Keep musical cost separate from seconds, so users can choose
            // an intact phrase over a slightly more accurate duration.
            int penalty = right == null ? name switch
            {
                "Repeat phrase" => left.HotCues?.Any(q => q.Kind == HotCueKind.Loop &&
                    Math.Abs(q.At - left.Loop!.From) < 0.1) == true ? 0 : 2,
                "Remove one repeat" => 1,
                _ => 5
            } : 3 + Math.Max(0,
                Blend.Edge(_decks[index], _decks[last], options).Score - Blend.Edge(left, right, options).Score);
            Choices.Add(new(index, name, left, right, change, at) { Penalty = penalty });
        }

        for (int i = anchor + 1; i < _decks.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            Clip c = _decks[i];
            if (!Free(c)) continue;
            double from = c.FadeIn?.Tempo?.To ?? c.FadeIn?.To ?? c.In;
            double to = c.FadeOut?.Tempo?.From ?? c.FadeOut?.From ?? c.Out;
            if (c.Loop == null && c.Tracks.All(t => t.Loop == null) &&
                Repeat(c, from, to, extend) is { } loop)
            {
                var longer = c.Copy();
                longer.SetLoop(loop);
                Offer(i, "Repeat phrase", longer, loop.To);
            }
            if (c.Loop is { } old)
            {
                if (old.From >= from && old.To + (old.Times - 1) * (old.To - old.From) <= to &&
                    !c.CoversHighlight(old.From, old.To) && !Refrain(c, old.From, old.To))
                {
                    var shorter = c.Copy();
                    shorter.SetLoop(old.Times == 2 ? null : old with { Times = old.Times - 1 });
                    Offer(i, "Remove one repeat", shorter, old.To);
                }
                continue;
            }
            var time = new TimeMap(c.Speed, c.Tempo);
            if (i == 0 && c.FadeIn == null)
            {
                double limit = Math.Min(c.FirstHighlight, to - 8);
                double start = Beats.Snap(c, Math.Min(limit, time.ToArranged(time.ToHeard(c.In) + cut)));
                if (start > c.In && start <= limit)
                {
                    var intro = c.Copy();
                    intro.In = start;
                    Offer(i, "Shorten intro", intro, start);
                }
            }
            if (i + 1 < _decks.Length && options.Bars < 32 && Free(_decks[i + 1]) &&
                _decks[i + 1].Loop == null && c.FadeOut != null)
            {
                Clip a = c.Copy(), b = _decks[i + 1].Copy();
                if (Blend.Redraw(a, b, options.Blend with { Bars = options.Bars * 2 }) &&
                    b.Start >= a.Start && a.FadeOut is { } f && f.To - f.From > c.FadeOut.To - c.FadeOut.From + 0.01)
                    Offer(i, "Lengthen crossfade", a, f.From, b);
            }
            if (i == _decks.Length - 1 && c.FadeOut == null)
            {
                double limit = Math.Max(Math.Max(c.In + 8, from + 1), c.LastHighlight + 0.2);
                double end = Beats.Snap(c, Math.Max(limit, time.ToArranged(Math.Max(0, time.ToHeard(c.Out) - cut))));
                if (end < limit || end >= c.Out) continue;
                var tail = c.Copy();
                tail.Out = end;
                double fade = Math.Max(Math.Max(from, c.LastHighlight), end - Math.Min(8, (end - c.In) / 4));
                double level = c.Volume.At(fade);
                tail.Volume.Points.RemoveAll(p => p.At >= fade);
                tail.Volume.Add(fade, level);
                tail.Volume.Add(end, 0);
                Offer(i, "Shorten outro", tail, end);
            }
        }
        Choices.Sort((a, b) => (Math.Abs(error + a.Delta), a.Penalty, a.Index)
            .CompareTo((Math.Abs(error + b.Delta), b.Penalty, b.Index)));
    }

    private static bool Refrain(Clip clip, double from, double to)
    {
        if (to <= from || clip.Analysis is not { Patterns: { } grid, Bpm: > 0 } scan) return false;
        int first = Math.Max(0, (int)Math.Floor((from - scan.FirstBeat) * scan.Bpm.Value / 240));
        int end = Math.Min(grid.Pulse.Length, (int)Math.Ceiling((to - scan.FirstBeat) * scan.Bpm.Value / 240));
        for (int i = first; i < end; i++)
            if (grid.Part(i) == DjPart.Refrain) return true;
        return false;
    }

    private static TuneLoop? Repeat(Clip c, double from, double to, double gap)
    {
        // Prefer a marked loop or a phrase with similar activity on either side of the seam.
        var bars = Beats.Lines(c, from + 0.001, to - 0.001).Where(b => b.Number % 4 == 0).Take(4096).ToArray();
        TuneLoop? best = null;
        double cost = double.PositiveInfinity;
        var map = new TimeMap(c.Speed, c.Tempo);
        foreach (int length in new[] { 2, 4, 8, 16, 32 })
            for (int j = length; j < bars.Length; j++)
            {
                double start = bars[j - length].At, end = bars[j].At;
                if (c.CoversHighlight(start, end) || Refrain(c, start, end) || c.Volume.At(end) < 0.9 ||
                    c.Tempo.Points.Any(p => p.At >= start && p.At <= end)) continue;
                double penalty = 0;
                if (c.Analysis is { Patterns: { } grid, Bpm: > 0 } scan)
                {
                    int a = (int)Math.Round((start - scan.FirstBeat) * scan.Bpm.Value / 240);
                    int b = (int)Math.Round((end - scan.FirstBeat) * scan.Bpm.Value / 240);
                    if (a >= 0 && b < grid.Pulse.Length && b > a)
                    {
                        if (grid.Pulse[a] < 30 || grid.Pulse[b] < 30) continue;
                        penalty = Math.Abs(grid.Pulse[a] - grid.Pulse[b]) / 100.0;
                    }
                }
                if (c.HotCues?.Any(q => q.Kind == HotCueKind.Loop && Math.Abs(q.At - start) < 0.1) == true)
                    penalty -= 1;
                double distance = Math.Abs(gap - (map.ToHeard(end) - map.ToHeard(start)));
                if (distance + penalty >= cost) continue;
                cost = distance + penalty;
                best = new(start, end, 2) { CrossfadeMs = 10 };
            }
        return best;
    }

    internal TimingOption[] Suggestions(TimingPriority priority, double? peak, double? calm, CancellationToken cancel)
    {
        if (_mix.Options is not { TargetSeconds: > 0 } options || Choices.Count == 0) return [];
        List<TimingPoint> goals = [];
        if (peak != null || calm != null)
        {
            var available = _decks.Index().Where(p => p.Index > 0)
                .Select(p => (p.Index, Energy: EnergyGoal.Activity(p.Item, p.Item.Out), Clip: p.Item))
                .Where(p => p.Energy.HasValue).ToArray();
            if (available.Length == 0)
                throw new InvalidOperationException("No measured energy yet. Finish analysis or clear the optional times.");
            if (peak is { } high)
            {
                // Pick the strongest entry that still leaves a subsequent
                // measured tune for the requested cool-down.
                var candidates = available.Where(p => calm == null || p.Index < available[^1].Index).ToArray();
                if (candidates.Length == 0)
                    throw new InvalidOperationException("Peak and cool-down need two measured entrances.");
                var anchor = candidates.OrderByDescending(p => p.Energy).ThenBy(p => Math.Abs(p.Clip.Start - high)).First();
                goals.Add(new("Peak", anchor.Index, anchor.Clip.Title, anchor.Clip.Start, high));
            }
            if (calm is { } low)
            {
                var anchor = available.Where(p => goals.Count == 0 || p.Index > goals[0].Index)
                    .OrderBy(p => p.Energy).ThenBy(p => Math.Abs(p.Clip.Start - low)).First();
                goals.Add(new("Cool-down", anchor.Index, anchor.Clip.Title, anchor.Clip.Start, low));
            }
        }
        return TargetSelection.Search(Choices, Duration - options.TargetSeconds, priority, [.. goals], cancel);
    }

    internal TargetEdit[] Suggest(CancellationToken cancel = default)
    {
        if (_mix.Options is not { TargetSeconds: > 0 } options || Choices.Count == 0) return [];
        double error = Duration - options.TargetSeconds;
        return TargetSelection.Combine(Choices, error, cancel);
    }

    internal Mix Build(IEnumerable<TargetEdit> selected, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        Mix draft = _mix.WorkingCopy();
        var changes = selected.OrderBy(e => e.Index).ToArray();
        var index = draft.Clips.Index().ToDictionary(p => p.Item.Id, p => p.Index);
        int next = 0;
        double shift = 0;
        for (int i = 0; i < _decks.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (next < changes.Length && changes[next].Index == i)
            {
                var edit = changes[next++];
                if (!Choices.Contains(edit) || next < changes.Length && changes[next].Overlaps(edit))
                    throw new InvalidOperationException("Choose only one adjustment per tune.");
                Put(i, edit.Left);
                if (edit.Right != null) Put(++i, edit.Right);
                shift += edit.Delta;
            }
            else if (shift != 0)
            {
                Clip c = draft.Clips[index[_decks[i].Id]];
                c.BuiltStart = c.Start = c.Start + shift;
            }
        }
        return draft;

        void Put(int i, Clip clip)
        {
            var copy = clip.Copy();
            copy.Start += shift;
            MixUpdate.MarkBuilt(copy);
            draft.Clips[index[_decks[i].Id]] = copy;
        }
    }
}
