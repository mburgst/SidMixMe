using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal enum CompareBy { Occurrence, Position, Transition }

internal sealed record StudioRow(string Label, Clip? Current, Clip? Draft, double? Seconds = null,
    Clip? OutgoingA = null, Clip? OutgoingB = null)
{
    public override string ToString() => Label;

    internal string Changes(Mix current, Mix draft)
    {
        if (Seconds != null) return $"Same mix position   ·   {Label}";
        if (Current == null) return "Added to the draft";
        if (Draft == null) return "Removed from the draft";
        var a = Current;
        var b = Draft;
        // Use the same change categories as the project variants. Restrict
        // comparison to this occurrence or handover and the linked samples.
        static Mix Slice(Mix mix, Clip entry, Clip? outgoing) => new()
        {
            Options = mix.Options,
            Clips = [.. mix.Clips.Where(c => c == entry || c == outgoing ||
                c.Sample is { } sample && (sample.HostId == entry.Id || sample.HostId == outgoing?.Id))]
        };
        var diff = VariantComparison.Between(Slice(current, a, OutgoingA), Slice(draft, b, OutgoingB));
        List<string> changes = [];
        if (a.Start != b.Start) changes.Add($"start {TimelineView.Clock(a.Start, true)} → {TimelineView.Clock(b.Start, true)}");
        if (a.In != b.In || a.Out != b.Out) changes.Add("trim");
        if (a.Loop != b.Loop) changes.Add("repeat");
        if (diff.DifferentEdges > 0) changes.Add("transition");
        else if (a.Transition != b.Transition || a.FadeIn?.From != b.FadeIn?.From || a.FadeIn?.To != b.FadeIn?.To ||
            a.FadeOut?.From != b.FadeOut?.From || a.FadeOut?.To != b.FadeOut?.To) changes.Add("fade");
        if (a.Locked != b.Locked || a.LockTransition != b.LockTransition) changes.Add("lock");
        if (a.Gain != b.Gain || a.LevelDb != b.LevelDb || a.Mute != b.Mute || a.Solo != b.Solo) changes.Add("level");
        if (diff.TempoChanges > 0) changes.Add("tempo");
        if (diff.AutomationChanges > 0) changes.Add("automation");
        if (diff.EffectChanges > 0) changes.Add("effects");
        if (diff.VoiceChanges > 0) changes.Add("voices");
        if (diff.SampleChanges > 0) changes.Add("DJ samples");
        return changes.Count == 0 ? "Same timing, level and fades" : string.Join("   ·   ", changes);
    }

    internal (PreviewSwitch.Region? Current, PreviewSwitch.Region? Draft) Regions(Mix current, Mix draft)
    {
        if (Seconds is { } at)
        {
            // Use one clock for both slices. Mapping a bar relative to two
            // different clip entries would move playback away from this second.
            Clip anchor = Draft ?? Current!;
            double lo = Math.Max(0, at - 4), hi = at + 12;
            if (Current != null) hi = Math.Min(hi, AutoMix.Duration(current.Clips));
            if (Draft != null) hi = Math.Min(hi, AutoMix.Duration(draft.Clips));
            return (Current == null ? null : new(current, lo, hi, anchor),
                Draft == null ? null : new(draft, lo, hi, anchor));
        }
        static PreviewSwitch.Region? At(Mix mix, Clip? clip)
        {
            if (clip == null) return null;
            var (from, to) = MainWindow.PreviewRange(clip);
            if (clip.FadeIn == null) to = Math.Min(clip.Start + 15, MixPlan.EndOf(clip));
            return new(mix, from, to, clip);
        }
        return (At(current, Current), At(draft, Draft));
    }
}

internal static class StudioComparison
{
    internal static StudioRow[] Rows(Mix current, Mix draft, CompareBy mode, double? position = null)
    {
        var a = current.Decks.OrderBy(c => c.Start).ToArray();
        var b = draft.Decks.OrderBy(c => c.Start).ToArray();
        if (mode == CompareBy.Position)
        {
            // All deck and DJ layer entries are useful listening points.
            double endA = AutoMix.Duration(current.Clips), endB = AutoMix.Duration(draft.Clips);
            int i = -1, j = -1;
            List<StudioRow> times = [];
            var entries = current.Clips.Concat(draft.Clips).Select(c => c.Start);
            if (position is { } at) entries = entries.Append(at);
            foreach (double time in entries.Distinct().Order())
            {
                while (i + 1 < a.Length && a[i + 1].Start <= time) i++;
                while (j + 1 < b.Length && b[j + 1].Start <= time) j++;
                Clip? left = i < 0 || time >= endA ? null : a[i];
                Clip? right = j < 0 || time >= endB ? null : b[j];
                if (left != null || right != null)
                    times.Add(new($"{TimelineView.Clock(time, true)}   ·   {left?.Title ?? "—"} → {right?.Title ?? "—"}", left, right, time));
            }
            return [.. times];
        }

        bool pair = mode == CompareBy.Transition;
        var (positions, uncertain, _) = VariantComparison.Match(a, b);
        for (int i = 0; i < b.Length; i++)
        {
            int p = positions[i];
            if (p < 0) continue;
            // Do not guess which repeat was meant from a shared file name.
            if (uncertain[i] || a[p].SourceId != null && b[i].SourceId != null &&
                a[p].SourceId != b[i].SourceId && a[p].Id != b[i].Id) positions[i] = -1;
        }
        static string Describe(Clip[] array, int index, bool pair) =>
            (pair ? $"{array[index - 1].Title} #{array[index - 1].Song} → " : "") + $"{array[index].Title}  #{array[index].Song}";
        int first = pair ? 1 : 0;
        var used = new bool[a.Length];
        List<StudioRow> rows = [];
        for (int i = first; i < b.Length; i++)
        {
            int p = positions[i];
            if (pair && (p < 1 || positions[i - 1] != p - 1)) p = -1;
            if (p >= 0) used[p] = true;
            string label = p < 0 ? $"+ {i + 1}." : p == i ? $"{i + 1}." : $"{p + 1} → {i + 1}.";
            rows.Add(new($"{label}   {Describe(b, i, pair)}", p < 0 ? null : a[p], b[i],
                OutgoingA: pair && p > 0 ? a[p - 1] : null, OutgoingB: pair ? b[i - 1] : null));
        }
        for (int i = first; i < a.Length; i++)
            if (!used[i]) rows.Add(new($"− {i + 1}.   {Describe(a, i, pair)}", a[i], null));
        return [.. rows];
    }
}
