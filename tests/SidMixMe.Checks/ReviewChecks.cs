using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static class ReviewChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Tune(string name) => new() { Title = name, File = name + ".sid", Song = 1, Length = 90, Out = 90, Bpm = 120 };
        static SetlistLinks Links(Mix m) => SetlistLinks.Of(m, Blend.Transitions(m));

        var options = new AutoMixOptions();
        var mix = new Mix { Setlist = [Tune("One"), Tune("Two"), Tune("Two")], Options = options };
        mix.Clips = AutoMix.Plan(mix.Setlist, options, null, 8, default).Clips;
        mix.AppliedSetlist = SetlistState.Capture(mix);
        string saved = mix.ToJson();
        var fresh = Mix.FromJson(saved);
        var links = Links(fresh);
        check("a reopened mix links duplicate occurrences independently", !links.NeedsUpdate &&
            links.Entries[fresh.Setlist[2].Id].First == fresh.Clips[2] && links.Entries[fresh.Setlist[1].Id].First == fresh.Clips[1]);
        fresh.Setlist[0].Pinned = true;
        fresh.Clips[0].LockTransition = false;
        fresh.Clips[1].LockTransition = true;
        links = Links(fresh);
        check("a locked pair protects both rows and a pin does not stale the mix", !links.NeedsUpdate &&
            links.Entries[fresh.Setlist[0].Id].Locked && links.Entries[fresh.Setlist[1].Id].Locked);
        fresh.Setlist.Insert(1, Tune("Bridge"));
        check("a bridge flags the one pending addition without spurious reordering", Links(fresh).Pending == 1 &&
            Links(fresh).Entries[fresh.Setlist[1].Id].Status == "+");
        fresh.Setlist.RemoveAt(1);
        fresh.Setlist.Reverse();
        check("a real move flags the two swapped occurrences", Links(fresh).Entries.Values.Count(l => l.Moved) == 2);
        fresh.Setlist.Reverse();
        fresh.Setlist[1].MaxSeconds = 15;
        fresh.Setlist[2].SkipLeveling = true;
        check("an individual trim and a loudness choice need an update", Links(fresh).Entries.Values.Count(l => l.Changed) == 2);
        fresh.Setlist.RemoveAt(2);
        fresh.Options = options with { SmartTransitions = true };
        check("removals and project changes also trigger an export reminder", Links(fresh) is { Removed: 1, OptionsChanged: true });
        mix.AppliedSetlist = null;
        foreach (var clip in mix.Clips) clip.SourceId = null;
        check("legacy projects still match by file and song in occurrence order", Links(mix).Entries[mix.Setlist[2].Id].First == mix.Clips[2]);

        var pair = Blend.Transitions(mix)[0];
        TransitionReview.Set(mix, pair, true);
        var restored = Mix.FromJson(mix.ToJson());
        var again = Blend.Transitions(restored)[0];
        check("a checked transition remains checked on reopening", TransitionReview.Approved(restored, again));
        restored.Clips[2].Mute = true;
        check("unrelated edits do not clear a check", TransitionReview.Approved(restored, again));
        again.To.Title = "Display-only rename";
        check("renaming a title keeps its approval", TransitionReview.Approved(restored, again));
        var insert = Tune("Layer");
        insert.Start = again.To.Start + 0.1;
        insert.Out = 1;
        insert.Lane = 2;
        insert.Sample = new DjSample(again.To.Id, 0, 0.1, 1.1) { Layer = true };
        restored.Clips.Add(insert);
        check("a layer reopens just the affected handover", !TransitionReview.Approved(restored, again));
        TransitionReview.Set(restored, again, true);
        insert.Bass.Gain = 1.8;
        check("an effect on an overlapping layer invalidates approval", !TransitionReview.Approved(restored, again));
        insert.Bass.Gain = 1;
        check("an undone layer effect restores approval", TransitionReview.Approved(restored, again));
        insert.Start = 0;
        check("moving a layer away also invalidates its previous handover", !TransitionReview.Approved(restored, again));
        TransitionReview.Set(restored, again, true);
        insert.Gain = 0.2;
        check("an unrelated layer keeps the new approval", TransitionReview.Approved(restored, again));
        again.From.Speed = 0.94;
        check("changing either side invalidates a previous check", !TransitionReview.Approved(restored, again));
        var a = Tune("A");
        var b = Tune("B");
        b.Start = 94;
        var gap = Blend.Transitions(new Mix { Clips = [a, b] })[0];
        check("review with a gap includes both sides plus the complete gap",
            gap.HasIssue && MainWindow.ReviewRange(gap, 2, 8) == (88, 102));
    }
}
