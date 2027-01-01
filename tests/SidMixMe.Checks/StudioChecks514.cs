using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static class StudioChecks514
{
    internal static void Run(Action<string, bool> check)
    {
        static TargetEdit Edit(int i, double delta, bool pair = false, int penalty = 0) =>
            new(i, "Test", new Clip(), pair ? new Clip() : null, delta, 0) { Penalty = penalty };

        var six = Edit(1, -6);
        var four = Edit(2, -4);
        var eight = Edit(0, -8);
        var best = TargetSelection.Combine([eight, six, four], 10, default);
        check("6 + 4 solves a 10 s target exactly instead of the nearest single change of 8",
            best.SequenceEqual([six, four]));
        check("a crossfade owns both decks and excludes a conflicting repeat",
            TargetSelection.Combine([Edit(0, -6, true), Edit(1, -4), Edit(0, -8)], 10, default) is [{ Delta: -8 }]);
        check("a shorter cut plus a positive repeat can land exactly on the target",
            TargetSelection.Combine([Edit(0, -14), Edit(1, 4)], 10, default) is [{ Delta: -14 }, { Delta: 4 }]);
        check("an exact solution favours fewer changes, then the better musical fit",
            TargetSelection.Combine([Edit(0, -10, true, 10), six, four, Edit(3, -10)], 10, default)
                is [{ Index: 3 }]);
        bool cancelled = false;
        try { TargetSelection.Combine([eight, six, four], 10, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check("an obsolete target search can be cancelled", cancelled);

        var plan = PlanningChecks512.TimeProposal();
        string untouched = plan.After.ToJson();
        var studio = new StudioDraft(plan);
        var choice = new SelectiveMix(studio.Mix, studio.Mix.Options!).Build(new HashSet<int>(), new HashSet<int> { 0 });
        studio.Update(choice.Draft, "Lock");
        var edits = new TargetEdits(studio.Mix, plan.Before.Setlist, default);
        var adjusted = edits.Build(edits.Suggest());
        studio.Update(adjusted, "Timing");
        check("one studio draft combines a locked pair with an exact time adjustment",
            studio.Mix.Clips[1].LockTransition && studio.Mix.Clips[1].Start == plan.After.Clips[1].Start &&
            Math.Abs(studio.Summary.Duration - studio.Mix.Options!.TargetSeconds) < 0.001 && plan.After.ToJson() == untouched);
        studio.Undo();
        check("draft undo reverts the duration change alone", studio.Mix.Clips[1].LockTransition &&
            studio.Summary.Duration == plan.Proposed.Duration && plan.StudioDraft == null);
        studio.Undo();
        check("a discarded studio session leaves the proposal unchanged", !studio.CanUndo &&
            studio.Mix.ToJson() == new StudioDraft(plan).Mix.ToJson() && plan.After.ToJson() == untouched);

        var mix = DjEditorChecks512.Fixture();
        var draft = MixProposal.ForSelection(mix, mix.Options!);
        studio = new(draft);
        var sample = mix.Clips.First(c => c.Sample != null);
        var other = DjMix.Alternatives(studio.Mix, sample, mix.Options!.Blend, null, 1, 0.5, 4)[0].Build();
        studio.ChangeSample(sample, other);
        studio.ChangeSample(other, null);
        check("disabling a replacement affects the private draft only",
            studio.Mix.Clips.Single(c => c.Id == sample.Id).Mute && !sample.Mute && !other.Mute);
        check("a changed DJ insert is reported with its host tune",
            StudioComparison.Rows(mix, studio.Mix, CompareBy.Occurrence)
                .Any(r => r.Changes(mix, studio.Mix).Contains("DJ samples")));
        studio.Undo();
        studio.Accept();
        check("Apply hands off the replacement without editing the original",
            draft.StudioDraft?.Clips.Contains(other) == true && mix.Clips.Contains(sample));

        // Two separate occurrences of the same file and song, plus a new layer.
        var left = plan.After.WorkingCopy();
        left.Clips[2].File = left.Clips[0].File;
        left.Clips[2].Title = left.Clips[0].Title;
        var right = left.WorkingCopy();
        foreach (var clip in right.Clips) clip.Id = Guid.NewGuid().ToString("N");
        (right.Clips[0].Start, right.Clips[1].Start) = (right.Clips[1].Start, right.Clips[0].Start);
        right.Clips.Insert(0, sample);
        var rows = StudioComparison.Rows(left, right, CompareBy.Occurrence);
        check("A–B–A–C and B–A–A–C compare by occurrence despite the inserted DJ layer",
            rows.Length == 4 && rows[0].Current == left.Clips[1] && rows[1].Current == left.Clips[0] &&
            rows[2].Current == left.Clips[2] && rows.All(r => r.Current!.SourceId == r.Draft!.SourceId));
        rows = StudioComparison.Rows(left, right, CompareBy.Transition);
        check("only the unbroken A–C handover compares as the same pair",
            rows.Length == 5 && rows.Count(r => r.Current == null) == 2 && rows.Count(r => r.Draft == null) == 2 &&
            rows.Single(r => r.Current != null && r.Draft != null).Current == left.Clips[3]);
        var atLayer = StudioComparison.Rows(left, right, CompareBy.Position).Single(r => r.Seconds == sample.Start);
        var regions = atLayer.Regions(left, right);
        check("time comparisons use the same second and clock across arrangements",
            regions.Current != null && regions.Draft != null && regions.Current.From == regions.Draft.From &&
            regions.Current.To == regions.Draft.To && regions.Current.Anchor == regions.Draft.Anchor);
    }
}
