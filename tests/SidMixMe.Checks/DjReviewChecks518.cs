using SidMixMe.Mixing;

internal static class DjReviewChecks518
{
    internal static void Run(Action<string, bool> check, AutoMixOptions profile, Clip[] clips)
    {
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
            weak >= 0 && bars[weak].Beat is >= 1 and <= 4 && bars[weak].Reason.Contains("Out V3"));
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
