using SidMixMe.Gui;
using SidMixMe.Sid;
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
        check("adaptive time search allows more precision on short sets",
            TargetSelection.Capacity(8) > TargetSelection.Capacity(500));
        var exact = Edit(0, -10, penalty: 20);
        var balanced = Edit(0, -9.75, penalty: 5);
        var musical = Edit(0, -9, penalty: 1);
        TimingOption[] Plans(TimingPriority priority) =>
            TargetSelection.Search([exact, balanced, musical], 10, priority, [], default);
        check("three alternatives trade time against edit cost within the chosen tolerance",
            Plans(TimingPriority.Closest) is [{ Seconds: 0 }, _, _] &&
            Plans(TimingPriority.Balanced)[0].Changes[0] == balanced &&
            Plans(TimingPriority.Musical)[0].Changes[0] == musical);
        var beforePeak = Edit(0, -10);
        var afterPeak = Edit(2, -10);
        check("same-duration solutions distinguish the actual peak entrance",
            TargetSelection.Search([beforePeak, afterPeak], 10, TimingPriority.Closest,
                [new TimingPoint("Peak", 1, "Lead", 100, 100)], default)[0].Changes.Single() == afterPeak);
        var measured = PlanningChecks512.TimeProposal();
        foreach (var (i, c) in measured.After.Clips.Index())
            c.Analysis = new TuneAnalysis(120, 0, "C", 0) { Sections = new([
                new TuneSection(0, 240, 120, 0, 1, null) { Energy = i switch { 2 => 1, 3 => 0.1, _ => 0.5 } }
            ]) };
        var times = new TargetEdits(measured.After, measured.Before.Setlist, default);
        var goals = times.Suggestions(TimingPriority.Closest, 460, 710, default);
        check("intermediate goals follow the strongest measured entrance and the following quieter tune",
            goals.Length > 0 && goals[0].Milestones.Contains("Peak · SID 3") &&
            goals[0].Milestones.Contains("Cool-down · SID 4") &&
            Math.Abs(AutoMix.Duration(times.Build(goals[0].Changes).Clips) - measured.After.Options!.TargetSeconds) < 0.5);
        var protectedTune = PlanningChecks512.TimeProposal();
        protectedTune.After.Clips[^1].Solo = true;
        check("a protected solo cannot be trimmed by timing edits",
            new TargetEdits(protectedTune.After, protectedTune.Before.Setlist, default).Choices.Count == 0);

        var plan = PlanningChecks512.TimeProposal();
        plan.Before.SetlistName = "Night set";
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
        studio.Redo();
        studio.Redo();
        check("both draft changes can be redone without touching the parent",
            studio.Mix.ToJson() == adjusted.ToJson() && !studio.CanRedo && plan.StudioDraft == null);
        studio.Undo();
        studio.SetTarget(1010);
        check("a new draft edit clears only the forward history", !studio.CanRedo && studio.CanUndo);

        var group = new StudioDraft(plan);
        var originalDraft = group.Mix.ToJson();
        var otherDraft = group.Mix.WorkingCopy();
        var cue = new TransitionSettings(4, TransitionShape.Linear, TransitionTempo.Keep, false);
        otherDraft.Clips[1].Transition = cue;
        otherDraft.Clips[2].Transition = cue;
        var compare = VariantComparison.Between(group.Mix, otherDraft);
        var rows516 = StudioTransfer.Describe(group.Mix, otherDraft, compare);
        var picked = rows516.Where(r => r.Edge?.Changed == true).Select(r => r.Edge!).Reverse().ToArray();
        var batch = StudioTransfer.Build(group.Mix, picked, default);
        check("several saved recipes preview together in playback order without editing the current draft",
            batch.Edges.Length == 2 && batch.Edges[0].To == group.Mix.Clips[1].Id &&
            group.Mix.ToJson() == originalDraft && !group.CanUndo);
        group.TakeTransitions(batch);
        check("both selected neighbouring transitions use their saved recipes",
            group.Mix.Clips[1].Transition == cue && group.Mix.Clips[2].Transition == cue &&
            group.Mix.Clips[3].Transition == plan.After.Clips[3].Transition);
        group.Undo();
        check("one draft undo restores every transferred pair", !group.CanUndo && group.Mix.ToJson() == originalDraft);
        var frozen = group.Mix.WorkingCopy();
        frozen.Clips[2].Locked = true;
        var conflicts = StudioTransfer.Describe(frozen, otherDraft, VariantComparison.Between(frozen, otherDraft));
        bool blocked = false;
        try { StudioTransfer.Build(frozen, picked, default); }
        catch (InvalidOperationException) { blocked = true; }
        check("blocked transfer reports locked neighbours and discards all partial edits",
            blocked && frozen.Clips[1].Transition == null && conflicts.Count(c => c.Conflict == "Locked in current draft") == 2);
        var key = "test-studio-" + Guid.NewGuid().ToString("N");
        try
        {
            StudioStorage.Save(key, studio.Mix, null);
            bool duplicate = false;
            try { StudioStorage.Save(key, plan.After, null); }
            catch (InvalidOperationException) { duplicate = true; }
            var restored = StudioStorage.Load(key, null);
            var active = new StudioDraft(plan);
            active.Resume(restored, key);
            check("named drafts round-trip their constraints and restore as a private edit",
                duplicate && restored.SetlistName == "Night set" &&
                 active.Mix.Options?.TargetSeconds == 1010 && active.Mix.Clips[1].LockTransition &&
                active.CanUndo && active.TimelineOnly && plan.After.ToJson() == untouched);
            active.Undo();
            restored.Setlist[0].Song++;
            bool stale = false;
            try { active.Resume(restored, key); }
            catch (InvalidOperationException) { stale = true; }
            check("a draft from another subtune cannot replace this setlist", stale && !active.CanUndo);
            var saved = StudioStorage.Load(key, null);
            var recipe = VariantComparison.Between(active.Mix, saved).Choices.First();
            active.TakeTransition(recipe);
            check("a single saved recipe transfers independently of target and locks",
                active.CanUndo && active.Mix.Options!.TargetSeconds == plan.After.Options!.TargetSeconds &&
                !active.Mix.Clips[1].LockTransition && plan.After.ToJson() == untouched);
            bool invalid = false;
            try { StudioStorage.Save("../other", studio.Mix, null); }
            catch (ArgumentException) { invalid = true; }
            check("draft names cannot leave their local folder", invalid);
        }
        finally { StudioStorage.Delete(key); }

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
