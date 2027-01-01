using SidMixMe.Audio;
using SidMixMe.Mixing;

/// <summary>Setlist decisions and the tempo actually heard throughout each transition.</summary>
internal static class TransitionChecks
{
    private static Clip Tune(double? bpm, string title = "Tune", double length = 120) =>
        new() { Bpm = bpm, Title = title, File = "same.sid", Length = length, Out = length };

    private static Mix Make(AutoMixOptions options, params Clip[] tunes) => new()
    {
        Options = options,
        Setlist = [.. tunes],
        Clips = AutoMix.Build(tunes, [.. tunes.Select(t => t.Length)], options.MostSeconds == 0 ? null : options.MostSeconds, options.Blend).Clips
    };

    private static bool WithinLimit(Mix mix) => mix.Clips.All(c =>
    {
        double limit = mix.Options!.MaxTempoPercent / 100.0;
        var time = new TimeMap(c.Speed, c.Tempo);
        // All extrema of a linearly interpolated speed curve are at knots or endpoints.
        return c.Tempo.Points.Select(p => p.At).Append(c.In).Append(c.Out)
            .All(t => Math.Abs(time.TempoAt(t) - 1) <= limit + 1e-8);
    });

    public static void Run(Action<string, bool> check)
    {
        var host = Tune(120, "Host", 80);
        var other = Tune(120, "Other", 30);
        other.Start = 90;
        var layer = Tune(120, "Drums", 15);
        layer.Start = 77;
        layer.Lane = 2;
        layer.Sample = new DjSample(host.Id, 0, 0, 15) { Layer = true };
        var layered = new Mix { Clips = [host, layer, other] };
        check("a sounding layer covers a break between decks without becoming a main transition",
            Blend.Transitions(layered) is [{ HasIssue: false, GapAt: null }]);
        layer.Out = 9;
        check("the uncovered interval begins where the sample ends",
            Blend.Transitions(layered) is [{ GapAt: 86, GapSeconds: 4 }]);
        layer.Mute = true;
        check("muting the sample restores the full gap", Blend.Transitions(layered) is [{ GapAt: 80, GapSeconds: 10 }]);
        layer.Mute = false;
        layer.Sample = null;
        layer.Start = 5;
        check("a full tune on the third lane stays editable and an earlier deck covers the overlap",
            Blend.Transitions(layered) is [_, { GapAt: 80, GapSeconds: 10 }]);

        var limited = new AutoMixOptions(MaxTempoPercent: 10);
        foreach (bool median in new[] { false, true })
        {
            string mode = median ? "median" : "glide";
            var options = limited with { MedianTempo = median };
            Mix mix = Make(options, Tune(94), Tune(120), Tune(120));
            var pairs = Blend.Transitions(mix);
            check($"{mode}: 94 and 120 cannot meet at ±10%, 120 and 120 stay in sync",
                WithinLimit(mix) && pairs is [{ Kind: TransitionKind.Faded, HasIssue: true }, { Kind: TransitionKind.Matched, HasIssue: false }]
                && pairs[0].Reason!.Contains("10%") && MixPlan.EndOf(pairs[0].From) - pairs[0].To.Start is > 0 and <= 3.00001
                && Math.Abs(pairs[0].From.Speed - (median ? 1.1 : 1)) < 1e-9);
            string saved = mix.ToJson();
            Mix loaded = Mix.FromJson(saved);
            check($"{mode}: the reason survives saving and reopening",
                loaded.ToJson() == saved && loaded.Options == options && Blend.Transitions(loaded)[0].Reason == pairs[0].Reason);
            loaded.Options = new AutoMixOptions();
            check("new defaults leave an existing mix alone", Blend.Transitions(loaded)[0].Reason == pairs[0].Reason);
            Blend.All(loaded, loaded.Options.Blend);
            check("blending again removes a resolved warning", Blend.Transitions(loaded).All(t => !t.HasIssue));

            var possible = Make(options with { MaxTempoPercent = 15 }, Tune(94), Tune(120), Tune(120));
            check($"{mode}: 94 and 120 stay in step in their shared ±15% range",
                WithinLimit(possible) && Blend.Transitions(possible).All(t => t.Kind == TransitionKind.Matched && Together(t)));
        }

        Mix half = Make(limited with { MaxTempoPercent = 6 }, Tune(60), Tune(120));
        check("half-time still fits a ±6% limit", Blend.Transitions(half)[0].Kind == TransitionKind.Matched && WithinLimit(half));
        Mix pair = Make(limited, Tune(94), Tune(120));
        string? done = Blend.Between(pair, pair.Clips[0], pair.Clips[1], limited.Blend);
        check("blending one pair reports the same reason as the full mix",
            done is not null && done.Contains(Blend.Transitions(pair)[0].Reason!) && WithinLimit(pair));
        Blend.ResetTempo(pair, pair.Clips, limited.Blend);
        check("resetting both tempos preserves a necessary free fade", pair.Clips.All(c => !c.ChangesTempo)
            && Blend.Transitions(pair)[0].Kind == TransitionKind.Faded);
        Clip manual = Tune(120);
        (manual.Speed, manual.SpeedByHand) = (1.25, true);
        Mix byHand = Make(limited with { MedianTempo = true }, manual, Tune(120));
        check("a manual speed outside the limit is kept, without forcing the next tune to follow",
            byHand.Clips[0].Speed == 1.25 && byHand.Clips[1].Speed == 1 && byHand.Clips.All(c => c.Tempo.IsEmpty)
            && Blend.Transitions(byHand)[0].Reason!.Contains("manual"));
        Mix missing = Make(limited, Tune(null, "No grid"), Tune(120));
        missing.Clips[0].FadeOut = missing.Clips[0].FadeOut! with { Timed = null };
        missing.Clips[1].FadeIn = missing.Clips[1].FadeIn! with { Timed = null };
        var noGrid = Blend.Transitions(Mix.FromJson(missing.ToJson()))[0];
        check("older projects still identify the tune without a beat", noGrid.Kind == TransitionKind.Faded && noGrid.Reason!.Contains("No grid"));
        Mix tiny = Make(limited, Tune(100), Tune(100, length: 0.4));
        check("a very short tune follows safely with an explanation",
            Blend.Transitions(tiny) is [{ Kind: TransitionKind.Sequential, HasIssue: true }] && tiny.Clips[1].Start == MixPlan.EndOf(tiny.Clips[0]));
        half.Clips[1].Start = MixPlan.EndOf(half.Clips[0]) + 3;
        check("a hand-made gap supersedes a saved transition", Blend.Transitions(half)[0] is { Kind: TransitionKind.Manual, Reason: "Gap of 3 s before the next tune." });

        Clip[] setlist = [Tune(120), Tune(95), Tune(120), Tune(94), Tune(121), Tune(90)];
        (setlist[2].Pinned, setlist[2].MaxSeconds) = (true, 0);
        (setlist[3].Pinned, setlist[3].MaxSeconds) = (true, 45);
        List<Clip> order = AutoMix.InBestOrder(setlist);
        check("pins stay in their slots, even for copies of a SID", order[0] == setlist[0] && order[2] == setlist[2]
            && order[3] == setlist[3] && order[1] == setlist[4] && order.ToHashSet().SetEquals(setlist));
        Mix project = Make(limited with { MostSeconds = 60 }, setlist);
        Mix back = Mix.FromJson(project.ToJson());
        check("a duration override can shorten a tune or let it play whole, independently of the default",
            back.Setlist[2] is { Pinned: true, MaxSeconds: 0 } && back.Setlist[3] is { Pinned: true, MaxSeconds: 45 }
            && back.Clips[0].Out <= 60 && back.Clips[2].Out > 90 && back.Clips[3].Out <= 45
            && back.Clips.All(t => !t.Pinned && t.MaxSeconds is null));
        string defaults = Make(new AutoMixOptions(), Tune(94), Tune(120)).ToJson();
        check("old defaults mean unlimited with no pinned tunes or overrides",
            !defaults.Contains("MaxTempoPercent") && !defaults.Contains("Pinned") && !defaults.Contains("MaxSeconds")
            && Mix.FromJson(defaults).Options!.MaxTempoPercent == 0);
        static bool Refused(Mix input)
        {
            try { Mix.FromJson(input.ToJson()); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        project.Setlist[3].MaxSeconds = -1;
        check("negative per-tune lengths are rejected", Refused(project));
        back.Options = limited with { MaxTempoPercent = -6 };
        check("invalid automatic tempo settings are rejected", Refused(back));
        pair.Clips[0].FadeOut = pair.Clips[0].FadeOut! with { Timed = new TimedFade(FadeCause.TempoLimit, int.MaxValue, 10) };
        check("invalid fade metadata is rejected", Refused(pair));
        Sweep(check);
        TransitionEditorChecks.Run(check);
    }

    private static bool Together(TransitionInfo pair)
    {
        Clip a = pair.From, b = pair.To;
        var x = new TimeMap(a.Speed, a.Tempo);
        var y = new TimeMap(b.Speed, b.Tempo);
        BlendMark left = a.FadeOut!, right = b.FadeIn!;
        for (int i = 0; i <= 16; i++)
        {
            double p = left.From + (left.To - left.From) * i / 16;
            double q = right.From + (right.To - right.From) * i / 16;
            if (Math.Abs(a.Start + x.ToHeard(p) - x.ToHeard(a.In) - (b.Start + y.ToHeard(q) - y.ToHeard(b.In))) > 1e-6)
                return false;
        }
        return true;
    }

    private static void Sweep(Action<string, bool> check)
    {
        var random = new Random(11);
        int failures = 0;
        for (int i = 0; i < 300; i++)
        {
            var options = new AutoMixOptions(Bars: 2 << (i % 5), MedianTempo: i % 2 == 0, MaxTempoPercent: (i % 3) switch { 0 => 6, 1 => 10, _ => 15 });
            Clip RandomTune() => new() { Bpm = random.Next(17) == 0 ? null : random.Next(70, 181), Length = random.Next(6, 121), FirstBeat = random.NextDouble() * 0.5 };
            var mix = Make(options, RandomTune(), RandomTune(), RandomTune());
            bool Correct() => WithinLimit(mix) && Blend.Transitions(mix).All(t => t.Kind != TransitionKind.Manual
                && (t.Kind == TransitionKind.Matched ? Together(t) : t.HasIssue));
            if (!Correct()) failures++;
            Blend.All(mix, options.Blend);
            if (!Correct()) failures++;
        }
        check($"glide and median throughout 300 varied mixes: {failures} timing or limit failures", failures == 0);
    }
}
