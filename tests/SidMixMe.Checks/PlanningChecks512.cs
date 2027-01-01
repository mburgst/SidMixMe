using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static class PlanningChecks512
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Source(int i) => new() { Title = $"SID {i}", File = $"source-{i}.sid", Length = 240, Out = 240, Song = 1, Bpm = 120 };
        var entries = Enumerable.Range(1, 4).Select(Source).ToList();
        var highlights = Clip.MergeHighlights([new(120, 153), new(6, 9), new(133, 158)]);
        check("Must Play merges only overlapping source ranges", highlights is [{ From: 6, To: 9 }, { From: 120, To: 158 }]);
        entries[0].MustPlay = highlights;
        entries[1].MustPlay = [new(0, 5), new(80, 107)];
        entries[3].MustPlay = [new(142, 149)];
        entries[0].MaxSeconds = 32;
        var options = new AutoMixOptions(MostSeconds: 60, TargetSeconds: 100, SmartTransitions: true);
        var mix = new Mix { Setlist = entries, Options = options };
        string original = mix.ToJson();
        var plan = MixProposal.Prepare(mix, options, 8, false, false, default);
        var clips = plan.After.Clips;
        check("a short target and manual cap yield to highlights, including the final fade",
            plan.Proposed.Duration > 300 && clips[0].Out >= 158 && clips[1].In == 0 && clips[1].FadeIn == null &&
            clips[1].Out >= 107 && clips[3].Out >= 149 && clips[3].Volume.At(148) == 1 && original == mix.ToJson());
        check("Must Play survives a project round-trip and contributes to pending setlist edits",
            Mix.FromJson(original).Setlist[0].MustPlay!.SequenceEqual(highlights)
            && SetlistChoice.GuideStamp(Source(1)) != SetlistChoice.GuideStamp(entries[0]));
        var bad = Source(0);
        bad.MustPlay = [new(-1, 5)];
        bool rejected = false;
        try { Mix.FromJson(new Mix { Setlist = [bad] }.ToJson()); }
        catch (InvalidDataException) { rejected = true; }
        check("invalid Must Play positions are refused on load", rejected);
        entries = [.. Enumerable.Range(1, 5).Select(Source)];
        options = new AutoMixOptions(MostSeconds: 120, Bars: 2);
        mix = new Mix { Setlist = entries, Options = options, Clips = AutoMix.Plan(entries, options, null, 8, default).Clips };
        original = mix.ToJson();
        var selective = new SelectiveMix(mix, options with { Bars = 8 });
        var edited = selective.Build(new HashSet<int> { 1 }, new HashSet<int> { 1 });
        var pairs = Blend.Transitions(edited.Draft);
        check("one selected transition changes while neighbouring fades and musical gaps stay intact",
            edited.Applied.SetEquals([1]) && pairs[1].To.LockTransition &&
            pairs[0].To.FadeIn == mix.Clips[1].FadeIn && pairs[2].From.FadeOut == mix.Clips[2].FadeOut &&
            pairs[1].To.FadeIn != mix.Clips[2].FadeIn && pairs.All(p => p.Kind == TransitionKind.Matched)
            && original == mix.ToJson());
        var next = Mix.FromJson(edited.Draft.ToJson());
        check("a pair lock survives reopening, protecting both sides",
            new SelectiveMix(next, options).Build(new HashSet<int> { 0, 1, 2 }, new HashSet<int>()).Applied.Count == 0);
        mix.Clips[0].Filter = 0.1;
        var untouched = new SelectiveMix(mix, options).Build(new HashSet<int> { 0 }, new HashSet<int>());
        check("a manual filter is never overwritten by partial optimization",
            untouched.Applied.Count == 0 && untouched.Draft.Clips[0].Filter == 0.1);
        mix.Clips[0].Locked = true;
        mix.Setlist[0].MustPlay = [new(160, 180)];
        bool conflict = false;
        try { MixProposal.Prepare(mix, options, 8, true, false, default); }
        catch (InvalidOperationException e) { conflict = e.Message.Contains("Must Play"); }
        check("Must Play reports a locked trim instead of discarding it", conflict && mix.Clips[0].Out < 160);
        TargetChoices(check);
        SelectionSpeed(check);
        StudioChecks514.Run(check);
    }

    private static Clip Entry(int i) => new()
        { Title = $"SID {i}", File = $"source-{i}.sid", Length = 240, Out = 240, Song = 1, Bpm = 120 };

    internal static MixProposal TimeProposal(int count = 4)
    {
        var list = Enumerable.Range(1, count).Select(Entry).ToList();
        var options = new AutoMixOptions(MostSeconds: 0, Bars: 2);
        var plan = MixProposal.Prepare(new Mix { Setlist = list }, options, 8, false, false, default);
        plan.After.Options = options with { TargetSeconds = (int)plan.Proposed.Duration - 16 };
        return plan;
    }

    private static void TargetChoices(Action<string, bool> check)
    {
        var plan = TimeProposal();
        var mix = plan.After;
        var list = plan.Before.Setlist;
        string original = mix.ToJson();
        var edits = new TargetEdits(mix, list, default);
        check("target edits include the intro, longer blends, repeat and final fade",
            edits.Choices.Select(x => x.Name).Distinct().Count() == 4);
        foreach (var edit in edits.Choices)
        {
            var changed = Mix.FromJson(edits.Build([edit]).ToJson());
            check($"timed edit {edit.Index} {edit.Name} preserves its neighbours and duration estimate",
                Math.Abs(AutoMix.Duration(changed.Clips) - edits.Duration - edit.Delta) < 1e-6 &&
                Blend.Transitions(changed).All(p => p.Kind == TransitionKind.Matched) &&
                changed.Clips.All(MixUpdate.StillAutomatic));
        }
        check("time edits are non-destructive", mix.ToJson() == original &&
            edits.Build([]).ToJson() == original);
        mix.Options = mix.Options! with { TargetSeconds = (int)edits.Duration + 8 };
        mix.Clips[1].LockTransition = true;
        mix.Clips[2].MustPlay = [new(0, 240)];
        MixUpdate.MarkBuilt(mix.Clips[2]);
        var longer = new TargetEdits(mix, list, default);
        var suggested = longer.Suggest();
        check("only the unprotected tail allows a musical repeat", suggested is [{ Index: 3, Delta: 8 }]);
        if (suggested.Length == 0) return;
        var extended = Mix.FromJson(longer.Build(suggested).ToJson());
        check("a timed repeat adds the requested bars without shifting a lock",
            extended.Clips[3].Loop is { Times: 2 } && extended.Clips[1].Start == mix.Clips[1].Start &&
            Math.Abs(AutoMix.Duration(extended.Clips) - mix.Options.TargetSeconds) < 1e-6);
        extended.Options = mix.Options with { TargetSeconds = (int)edits.Duration };
        var reduce = new TargetEdits(extended, list, default);
        check("removing a repeat returns to the original duration",
            reduce.Choices.Count == 1 && Math.Abs(AutoMix.Duration(reduce.Build(reduce.Choices).Clips) - edits.Duration) < 1e-6);
        extended.Clips[3].Locked = true;
        check("the assistant never moves a locked anchor", new TargetEdits(extended, list, default).Choices.Count == 0);
    }

    private static void SelectionSpeed(Action<string, bool> check)
    {
        var plan = TimeProposal(1000);
        var mix = plan.After;
        mix.Setlist = plan.Before.Setlist;
        var options = mix.Options! with { Bars = 4 };
        var planner = new SelectiveMix(mix, options);
        var selected = Enumerable.Range(0, 999).ToHashSet();
        var locks = new HashSet<int>();
        var draft = planner.Build(selected, locks);
        int draws = planner.Draws;
        List<double> samples = [];
        for (int n = 0; n < 60; n++)
        {
            int i = n / 2 * 29 % 999;
            if (!selected.Remove(i)) selected.Add(i);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            draft = planner.Preview(selected, locks);
            _ = Blend.Transitions(draft.Draft);
            _ = AutoMix.Duration(draft.Draft.Clips);
            samples.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        double p95 = samples.Order().ElementAt(56);
        Console.WriteLine($"Selective 1000 clips 60 edits p95 {p95:F2} ms, redraws {planner.Draws - draws}");
        var fresh = new SelectiveMix(mix, options).Build(selected, locks);
        check("unchanged pairs are reused and the 1000-clip selection matches a fresh build",
            draws == 999 && planner.Draws - draws <= 120 && draft.Applied.SetEquals(fresh.Applied) &&
            draft.Draft.Clips.Select(c => (c.BuiltStamp, c.Start)).SequenceEqual(fresh.Draft.Clips.Select(c => (c.BuiltStamp, c.Start))));
        bool aborted = false;
        try { planner.Build(selected, locks, new CancellationToken(true)); }
        catch (OperationCanceledException) { aborted = true; }
        check("an obsolete selective update is cancelled before copying the draft", aborted);
    }
}
