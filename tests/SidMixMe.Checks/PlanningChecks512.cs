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
    }
}
