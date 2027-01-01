using SidMixMe.Mixing;

internal static class DjReviewChecks518
{
    internal static void Run(Action<string, bool> check, AutoMixOptions profile, Clip[] clips)
    {
        var triplet = clips[..3].Select(c => c.Copy()).ToArray();
        var route = DjMix.WithSequence(triplet, profile.Blend);
        var links = route.Exits!;
        check("both transitions provide candidate exits for the middle tune", links.Count == 2 &&
            links.ContainsKey(triplet[0].Id) && links.ContainsKey(triplet[1].Id));
        var middle = triplet[1];
        if (links.TryGetValue(triplet[0].Id, out var firstPair))
        {
            var trial = DjMix.Ranked(triplet[0], middle, route, firstPair[0]).First();
            triplet[0].FadeOut = new(24, 32);
            middle.FadeIn = new(0, 8);
            double planned = DjMix.Lookahead(triplet[0], middle, route, trial);
            middle.FadeIn = new(16, 32);
            check("an entry leaving no usable exit to the third tune loses to an earlier one",
                planned < DjMix.Lookahead(triplet[0], middle, route, trial));
            middle.FadeIn = null;
        }
        double Cost(double leave, double bassIn = 0.5, double bassOut = 0.5, double fall = 0) =>
            DjMix.MiddleCost(middle, new(0, 8), bassIn, 0.1, leave, leave + 8, bassOut, fall, 3);
        check("middle tune gets room for its lead and bass without an immediate tempo reversal",
            Cost(16) == 0 && Cost(8) > Cost(16) && Cost(8, 0.95, 0.05) > Cost(8) && Cost(16, fall: -0.1) > Cost(16));
        middle.LockTransition = true;
        check("a locked middle transition interrupts lookahead", DjMix.WithSequence(triplet, profile.Blend).Exits?.Count == 0);
        middle.LockTransition = false;
        middle.Transition = new(4, TransitionShape.Mixer, TransitionTempo.Match, true);
        check("a manual middle transition interrupts lookahead", DjMix.WithSequence(triplet, profile.Blend).Exits?.Count == 0);

        var mix = new Mix { Clips = [clips[0].Copy(), clips[1].Copy()], Options = profile };
        mix.Clips[1].Start = 32;
        mix.Clips[1].Lane = 1;
        string original = mix.ToJson();
        var options = profile.Blend with { Style = "Groove Transfer" };
        var first = DjReview.Choices(mix, 0, 1, options)[0];
        first.Bass(0.25, bars: true);
        int loop = first.Left.Tracks.FindIndex(t => t.Loop?.Dj == true);
        first.Length(loop, 1);
        var cycle = first.Left.Tracks[loop].Loop;
        first.Keep(false, -1, true);
        first.Keep(false, loop, true);
        first.Keep(true, 2, true);
        var before = first.Mix.ToJson();
        first.Bass(0.75);
        first.ResetLoop(loop);
        first.Adjust(loop, DjHandle.Release, 0.6);
        first.ResetBass();
        var saved = Mix.FromJson(before);
        var held = DjHeldParts.From(saved.Clips[0], saved.Clips[1]);
        check("kept bass, outgoing loop and incoming guide are protected across save and reopen",
            first.Mix.ToJson() == before && held?.Locks.Bass == true && held.Locks.Voice(true, 2));
        var third = clips[2].Copy();
        third.Start = 80;
        saved.Clips.Add(third);
        string kept = saved.ToJson();
        check("whole-list DJ planning leaves a handover with held parts in place",
            Blend.All(saved, profile.Blend) == 0 && saved.ToJson() == kept);
        var variants = DjReview.Choices(mix, 0, 1, profile.Blend, held);
        check("regenerating only free parts preserves the cue, both bass ramps, loop source and lead entry",
            variants.Count > 0 && variants.All(take =>
                take.Held(false, -1) && take.Held(false, loop) && take.Held(true, 2) &&
                take.Choice.BassAt == 0.25 && take.Left.Tracks[loop].Loop == cycle &&
                take.Left.Bass.Curve.Points.SequenceEqual(first.Left.Bass.Curve.Points) &&
                take.Right.Bass.Curve.Points.SequenceEqual(first.Right.Bass.Curve.Points) &&
                take.Right.Tracks[2].Volume.Points.SequenceEqual(first.Right.Tracks[2].Volume.Points) &&
                first.Exit.From == take.Exit.From && first.Entry.From == take.Entry.From) && mix.ToJson() == original);

        first.SetLocks(null);
        first.Bass(0.5);
        check("releasing parts restores beat editing", first.Choice.BassAt == 0.5);
        // Keep both leads audible throughout, sharing register and attacks.
        first.Left.Tracks[2].Volume = new();
        first.Right.Tracks[2].Volume = new();
        first.Right.FadeIn = first.Entry with { Dj = first.Choice with { Guide = 3 } };
        var bars = first.Bars();
        int weak = Array.FindIndex(bars, b => b.Outgoing == 3 && b.Score < 95);
        check("per-bar scoring names the competing lead and beat", bars.Length == first.Beats / 4 &&
            weak >= 0 && bars[weak].Conflict && bars[weak].Beat is >= 1 and <= 4 && bars[weak].Reason.Contains("Out V3"));
        if (weak < 0) return;
        first.Keep(false, 2, true);
        check("a protected melody cannot be softened by bar review", first.Soften(weak) == null);
        first.Keep(false, 2, false);
        string previous = first.Mix.ToJson();
        var revert = first.Soften(weak);
        var improved = first.Bars();
        var fader = first.Left.Tracks[2].Volume;
        double span = (first.Exit.To - first.Exit.From) / bars.Length;
        check("a targeted edit improves the weak bar and leaves neighbouring bars intact",
            revert != null && improved[weak].Score > bars[weak].Score &&
            improved.Index().All(p => p.Item.Score >= bars[p.Index].Score) &&
            fader.At(first.Exit.From + span * weak - 0.001) == 1 &&
            fader.At(first.Exit.From + span * (weak + 1) + 0.001) == 1);
        revert?.Invoke();
        check("undoing the bar correction restores the exact draft", first.Mix.ToJson() == previous);

        var cut = first.Left.Copy();
        cut.LevelCuts = [new(2, 0, 0, 32, 32, 0.08)];
        check("a local level cut changes the DJ cache key and reduces masking",
            DjAuditionCache.Key(first.Left, first.Right, "a", "b", 0.5, bars.Length) !=
            DjAuditionCache.Key(cut, first.Right, "a", "b", 0.5, bars.Length) &&
            DjMix.RateBars(cut, first.Right, bars.Length, 3, 0.5, first.Choice.BreakBeats)[weak].Masking < bars[weak].Masking);
    }
}
