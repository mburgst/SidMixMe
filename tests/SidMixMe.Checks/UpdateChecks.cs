using SidMixMe.Audio;
using SidMixMe.Mixing;

internal static class UpdateChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Tune(string title) => new() { Title = title, File = title + ".sid", Song = 1, Bpm = 120, Length = 90, Out = 90 };
        var first = Tune("one");
        var second = Tune("two");
        var repeat = Tune("two");
        var extra = Tune("four");
        var options = new AutoMixOptions(60, 4);
        List<Clip> Build(params Clip[] items)
        {
            var (clips, _) = AutoMix.Build(items, options);
            foreach (var clip in clips) MixUpdate.MarkBuilt(clip);
            return clips;
        }
        var original = new Mix { Clips = Build(first, second, repeat), Options = options };
        string before = original.ToJson();
        var fresh = MixUpdate.Reconcile(Mix.FromJson(before), Build(first, second, repeat));
        check("applying the same setlist after save/load preserves IDs, levels, timing and curves",
            new Mix { Clips = fresh, Options = options }.ToJson() == before);
        Clip edited = original.Clips[1];
        edited.Filter = 0.4;
        edited.Gain = 0.7;
        edited.Volume.Add(20, 0.4);
        edited.In += 0.25;
        edited.Cues.Add(16);
        repeat.MaxSeconds = 34;
        second.SkipLeveling = true;
        var changed = MixUpdate.Reconcile(original, Build(first, second, repeat, extra));
        check("duplicates are tracked by occurrence, with a new tune and an updated duration",
            changed.Count == 4 && changed[1].Id == edited.Id && changed[2].Id == original.Clips[2].Id
            && changed[2].Out <= 34 && changed[3].Title == "four");
        check("manual trim, effects and a gain point survive an update with a level opt-out",
            changed[1].Filter == 0.4 && changed[1].Gain == 0.7 && changed[1].Volume.At(20) == 0.4
            && changed[1].In == edited.In && changed[1].Cues.SequenceEqual([16d]) && changed[1].SkipLeveling);
        check("an unedited automatic tune can leave the setlist",
            MixUpdate.Reconcile(original, Build(first, second)).Count == 2);
        var split = original.Clips[1].Copy();
        split.Id = Guid.NewGuid().ToString("N");
        split.Start += 22;
        split.In += 22;
        edited.Out = split.In;
        edited.FadeOut = split.FadeIn = null;
        original.Clips.Insert(2, split);
        var pieces = MixUpdate.Reconcile(original, Build(first, second, repeat, extra));
        check("both halves of a cut stay together and retain their trim and boundary",
            pieces.Count == 5 && pieces[2].Id == split.Id && pieces[1].Out == pieces[2].In
            && Math.Abs(MixPlan.EndOf(pieces[1]) - pieces[2].Start) < 0.001);

        var legacy = Mix.FromJson(before);
        foreach (Clip clip in legacy.Clips) clip.SourceId = clip.BuiltStamp = null;
        legacy.Clips[1].Bass.Gain = 0.6;
        var migrated = MixUpdate.Reconcile(legacy, Build(first, second, repeat));
        check("legacy manual edits and duplicate files are associated with distinct setlist occurrences",
            migrated[1].Bass.Gain == 0.6 && migrated.Select(c => c.SourceId).SequenceEqual([first.Id, second.Id, repeat.Id]));

        var pair = Mix.FromJson(before);
        var preset = TransitionPreset.BuiltIn.Single(p => p.Name == "Echo Out");
        check("an individual transition can be set before an update", Blend.Edit(pair, pair.Clips[0], pair.Clips[1], preset.Settings) is not null);
        var preserved = MixUpdate.Reconcile(pair, Build(first, second, repeat, extra));
        check("both halves of a custom transition survive",
            preserved[0].FadeOut?.Echo == true && preserved[1].Transition == preset.Settings
            && Blend.Transitions(new Mix { Clips = preserved })[0].Kind != TransitionKind.Manual);
        bool Reject(Mix project)
        {
            string snapshot = project.ToJson();
            try { MixUpdate.Reconcile(project, Build(first, extra, second, repeat)); }
            catch (InvalidOperationException) { return project.ToJson() == snapshot; }
            return false;
        }
        check("a custom transition cannot be split silently", Reject(pair));
        var anchors = Mix.FromJson(before);
        anchors.Clips[1].LockTransition = true;
        check("a conflicting setlist cannot split a locked transition or replace the timeline", Reject(anchors));
        var updated = MixUpdate.Reconcile(anchors, Build(first, second, repeat, extra));
        check("a locked pair survives an append exactly",
            new Mix { Clips = updated[..2] }.ToJson() == new Mix { Clips = anchors.Clips[..2] }.ToJson());
    }
}
