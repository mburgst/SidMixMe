using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class PlanningChecks58
{
    private static Clip Tune(int id, double activity, double length = 120)
    {
        var part = new TuneSection(0, length, 120, 0, 1, new VoiceRoles(1, 3, 2)) { Energy = activity, Key = "Am" };
        return new Clip
        {
            File = $"Test{id}.sid", Title = $"Test{id}", Song = 1, Bpm = 120, Key = "Am", Length = length, Out = length,
            Tracks = [new(), new(), new(), new()],
            Analysis = new TuneAnalysis(120, 0, "Am", 0) { Sections = new([part]), MusicEnd = length, Confidence = 1 }
        };
    }

    internal static void Run(Action<string, bool> check)
    {
        PlanningIncrementalChecks.Run(check);
        var options = new AutoMixOptions(Bars: 4, Energy: EnergyGoal.WarmUp);
        var set = new List<Clip> { Tune(1, 0), Tune(2, 1), Tune(3, 0.45), Tune(4, 0.2), Tune(5, 0.7) };
        set[2].Pinned = true;
        var mix = new Mix { Setlist = set, Options = options };
        string before = mix.ToJson();
        var warm = AutoMix.InBestOrder(set, options);
        check("warm-up keeps opener and pins while steering activity through the whole set",
            warm.SequenceEqual([set[0], set[3], set[2], set[4], set[1]]) && mix.ToJson() == before);
        var custom = options with { Energy = new EnergyGoal(0, 100, 45, 70, 20) };
        var order = AutoMix.InBestOrder(set, custom);
        check("custom quarter points invert the preferred energy order without moving pins",
            order[1] == set[1] && order[^1] == set[3] && order[2] == set[2]);
        var saved = new Mix { Options = custom };
        check("energy points survive project persistence and invalid percentages are rejected",
            Mix.FromJson(saved.ToJson()).Options == custom && !(options with { Energy = new(0, 30, 101, 80, 10) }).IsValid);
        check("festival and wave have different peaks", EnergyGoal.Wave.At(0.5) < EnergyGoal.Wave.At(0.25)
            && EnergyGoal.Festival.At(0.75) > EnergyGoal.Festival.At(1) && EnergyGoal.Party.At(0.25) > 0.8);
        var many = Enumerable.Range(0, 18).Select(i => Tune(i, i == 0 ? 0 : (18 - i) / 17.0)).ToList();
        var ordered = AutoMix.InBestOrder(many, options);
        check("large-set shortlist and slot exchanges respect the curve", ordered[0] == many[0] &&
            EnergyGoal.Activity(ordered[^1], 120) > EnergyGoal.Activity(ordered[1], 120));

        mix.Clips = AutoMix.Plan(set, options, null, 8, default).Clips;
        var alternative = Tune(6, 0.45, 60);
        before = mix.ToJson();
        var original = BridgeFinder.Rate(set[2], 2, mix, options);
        var trial = BridgeFinder.Replace(set, 2, alternative, options, 1, mix, 8, default);
        var pairs = Blend.Transitions(trial.Plan);
        check("replacement uses both real transitions, the shorter timeline and the current pin",
            trial.Into == AutoMix.Rate(pairs[1], options) && trial.Out == AutoMix.Rate(pairs[2], options)
            && trial.Duration < original.Duration && trial.PlayTime < original.PlayTime && trial.Candidate.Pinned
            && trial.Played.SourceId == trial.Candidate.Id && !alternative.Pinned && before == mix.ToJson());
        var close = BridgeFinder.Replace(set, 2, Tune(7, 0.45), options, 1, mix, 8, default);
        check("a similar activity and time budget improve the ranking", close.Fit(original) > trial.Fit(original));
        check("replacement at both ends scores only the available side",
            BridgeFinder.Replace(set, 0, alternative, options, 1, null, 0, default) is { HasInto: false, HasOut: true }
            && BridgeFinder.Replace(set, 4, alternative, options, 1, null, 0, default) is { HasInto: true, HasOut: false });
        mix.Clips[3].LockTransition = true;
        check("a protected exit blocks replacement", !BridgeFinder.CanReplace(mix, 2, true) && !BridgeFinder.CanReplace(mix, 2, false));
        mix.Clips[3].LockTransition = false;
        mix.Clips[2].Gain = 0.7;
        check("a manual edit cannot be lost to a timeline replacement", !BridgeFinder.CanReplace(mix, 2, true));

        var smooth = options with { SwapBass = false };
        var overlap = new Mix { Clips = AutoMix.Build([Tune(11, 0.5), Tune(12, 0.5)], smooth).Clips };
        var pair = Blend.Transitions(overlap)[0];
        var fit = AutoMix.Rate(pair, smooth);
        foreach (var clip in overlap.Clips)
        {
            var scan = clip.Analysis!;
            var section = scan.Sections!.Items[0] with { LeadActivity = 1, BassActivity = 1 };
            clip.Analysis = scan with { Sections = new([section]) };
        }
        var crowded = AutoMix.Rate(pair, smooth);
        var spans = OverlapFit.Inspect(pair.From, pair.To);
        check("the conflict strip separates simultaneous lead and bass clashes from quiet edges",
            spans.Any(s => s.Risk == HandoverRisk.Clash) && spans[0].Risk == HandoverRisk.Clear &&
            spans[0].From == pair.To.Start && spans.Zip(spans.Skip(1)).All(s => s.First.To == s.Second.From));
        pair.To.Tracks[0].Mute = true;
        check("muting only the incoming bass leaves a lead warning",
            OverlapFit.Inspect(pair.From, pair.To).Any(s => s.Risk == HandoverRisk.Melody));
        pair.To.Tracks[0].Mute = false;
        var choices = TransitionChoice.Compare(overlap, pair, smooth);
        check("the assistant explains competing leads and bass lines and offers a better voice swap",
            crowded.Reason.Contains("competing leads") && crowded.Reason.Contains("overlapping bass")
            && crowded.Score < fit.Score && choices.Any(c => c.Name == "Melody Swap" && c.Rating.Score > crowded.Score));
        pair.To.Tracks[1].Mute = true;
        check("a muted incoming lead leaves only the bass warning",
            OverlapFit.Inspect(pair.From, pair.To).Any(s => s.Risk == HandoverRisk.Bass));
        check("muting the incoming lead removes its conflict", AutoMix.Rate(pair, smooth).Score > crowded.Score);
        var details = pair.From.Analysis!;
        var bad = details.Sections!.Items[0] with { Bpm = 99, FirstBeat = 0.2, Key = "F#", Energy = 0 };
        pair.From.Analysis = details with { Sections = new([bad with { To = 40 }, details.Sections.Items[0] with { From = 40 }]) };
        var away = AutoMix.Rate(pair, smooth);
        pair.From.Analysis = details with { Sections = new([details.Sections.Items[0] with { To = 40 }, bad with { From = 40 }]) };
        var here = AutoMix.Rate(pair, smooth);
        check("local harmony, rhythm and grid drift matter only inside the audible overlap",
            here.Score < away.Score && here.Reason.Contains("grid drift") && here.Reason.Contains("rhythm mismatch")
            && here.Reason.Contains("local key clash") && !away.Reason.Contains("grid drift")
            && here.Score == AutoMix.Rate(pair, smooth, false).Score);
    }
}
