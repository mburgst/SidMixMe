using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class DjMixChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Tune(string title, VoiceRoles roles, double bpm = 120, int chips = 1) => new()
        {
            Title = title, File = title + ".sid", Song = 1, Length = 128, Out = 128, Bpm = bpm, Key = "Am",
            Tracks = [.. Enumerable.Range(0, chips * Clip.TracksPerChip).Select(_ => new Track())],
            Analysis = new TuneAnalysis(bpm, 0, "Am", 0) { Roles = roles, Confidence = 1, MusicEnd = 128 }
        };
        var options = new AutoMixOptions(Bars: 16, DjMix: true);
        Clip a = Tune("first", new(1, 2, 3)), b = Tune("second", new(3, 3, 1)), c = Tune("third", new(1, 3, 2));
        var input = new List<Clip> { a, b, c };
        string before = new Mix { Setlist = input }.ToJson();
        var built = AutoMix.Build(input, options);
        var mix = new Mix { Clips = built.Clips, Options = options };
        Clip left = mix.Clips[0], right = mix.Clips[1];
        var exit = left.FadeOut!;
        var entry = right.FadeIn!;
        double span = exit.To - exit.From;
        double At(double t) => exit.From + span * t;
        check("DJ Mix keeps source clips intact and loops a measured drum alongside a new lead",
            before == new Mix { Setlist = input }.ToJson() && built.Blended == 2 && span >= 30
            && left.Tracks[1].Loop is { Dj: true, CrossfadeMs: > 0 } loop && loop.From == exit.From
            && loop.Until == exit.To && loop.To - loop.From == 4
            && left.Tracks[1].Volume.At(At(0.2)) == 1 && left.Tracks[2].Volume.At(At(0.2)) == 0
            && right.Tracks[0].Volume.At(entry.From + span * 0.2) == 1);
        check("the two bass voices change on the downbeat while the old drums continue",
            left.Tracks[0].Volume.At(At(0.49)) == 1 && left.Tracks[0].Volume.At(At(0.51)) == 0
            && right.Tracks[2].Volume.At(entry.From + span * 0.49) == 0
            && right.Tracks[2].Volume.At(entry.From + span * 0.51) == 1
            && left.Tracks[1].Volume.At(At(0.65)) == 1 && left.Tracks[1].Volume.At(At(0.8)) == 0
            && left.Tracks[1].Volume.At(At(0.9)) > 0 && left.Bass.At(At(0.6)) == 0);
        check("each edge of a middle tune has its own automation", DjMix.LoopVoice(right) == 3
            && right.Tracks[2].Volume.At(right.FadeOut!.From - 1) == 1
            && right.Tracks[2].Volume.At(right.FadeOut.From + span * 0.67) is > 0 and < 1);

        var samples = mix.Clips.Where(t => t.Sample is not null).ToArray();
        check("each eligible break gets one isolated loop from a different SID on lane three",
            samples.Length == 3 && samples.All(t =>
            {
                var host = mix.Decks.Single(h => h.Id == t.Sample!.HostId);
                var voice = t.Tracks.Single(v => !v.Mute);
                return t.Lane == 2 && t.File != host.File && t.SourceId is null && MixUpdate.StillAutomatic(t)
                    && voice.Loop is { CrossfadeMs: > 0 } l && l.From == t.In && l.Until == t.Out
                    && (l.To - l.From) / t.Speed == 2 && t.Start >= host.Start && MixPlan.EndOf(t) <= MixPlan.EndOf(host)
                    && !mix.Decks.Any(d => d != host && d.Start < MixPlan.EndOf(t) && MixPlan.EndOf(d) > t.Start);
            }));
        check("inserts do not become transitions or change the duration",
            Blend.Transitions(mix).Count == 2 && AutoMix.Duration(mix.Clips) == mix.Decks.Max(MixPlan.EndOf));
        var live = new LiveStems([new short[8], new short[8], new short[8], new short[8]], [false], 1, 8);
        Array.Fill(live.Lengths, 8);
        live.Finish();
        var sound = new ClipSound(new StemSet(live), false, true, 1, null);
        var layer = samples.First(s => s.Sample is { Layer: true, HostVoice: > 0 });
        var bed = mix.Decks.Single(d => d.Id == layer.Sample!.HostId);
        int PlayingVoices(Mix source, double now)
        {
            var plan = MixPlan.Create(source, _ => sound);
            return plan.Clips.Where(p => p.Clip.Start <= now && now < p.End).Sum(p =>
            {
                double position = p.Time.ToArranged(p.HeardIn + now - p.Clip.Start);
                return p.Tracks.Count(t => t.Index % Clip.TracksPerChip != 3 && p.GainAt(t, position) > 0.1);
            });
        }
        check("the opening is clear for four bars and drums can layer over three voices",
            samples.Min(s => s.Start) >= 8 && PlayingVoices(mix, layer.Start + 1) == 4);
        var extra = layer.Copy();
        extra.Id = Guid.NewGuid().ToString("N");
        extra.Lane = 3;
        check("additional layers are independent of the number of SID voices or lanes",
            PlayingVoices(new Mix { Clips = [bed, layer, extra] }, layer.Start + 1) == 5);
        var insert = samples.First(s => s.Sample is { Layer: false, HostVoice: > 0 });
        var parent = mix.Decks.Single(h => h.Id == insert.Sample!.HostId);
        int index = insert.Sample!.HostVoice - 1;
        double at = parent.In + insert.Start - parent.Start + 0.1;
        double Level() => MixPlan.Create(mix, _ => sound).Clips.Single(p => p.Clip.Id == parent.Id)
            .Tracks[index].Settings.Volume.At(at);
        double ducked = Level();
        var binding = insert.Sample!;
        insert.Sample = binding with { Layer = true };
        check("layering a bass is reversible and persists with a hand-edited sample",
            Level() == 1 && Mix.FromJson(mix.ToJson()).Clips.Single(t => t.Id == insert.Id).Sample!.Layer &&
            AutoMix.Plan(input, options, mix, 0, default).Clips.Single(t => t.Id == insert.Id).Sample!.Layer);
        insert.Sample = binding;
        insert.Mute = true;
        check("only an audible sample lowers its counterpart, leaving the host automation untouched",
            ducked < 0.2 && Level() == 1 && parent.Tracks[index].Volume.At(at) == 1);
        var update = AutoMix.Plan(input, options, mix, 0, default).Clips;
        check("Update mix preserves a hand edit and produces no duplicate sample",
            update.Count == 6 && update.Single(t => t.Id == insert.Id).Mute);
        insert.Mute = false;

        string json = mix.ToJson();
        var loaded = Mix.FromJson(json);
        check("DJ Mix survives a reload without analysis", loaded.Options == options && loaded.ToJson() == json
            && loaded.Clips.Count(c => c.Sample is not null) == 3 && loaded.Clips[0].Analysis is null && DjMix.LoopVoice(loaded.Clips[0]) == 2);
        var saved = Mix.FromJson(json);
        var tail = saved.Decks.Last();
        var lastSample = saved.Clips.Single(t => t.Sample?.HostId == tail.Id);
        double original = lastSample.Start;
        tail.Start += 3;
        DjMix.Follow(saved, options.Blend);
        check("a later sample follows its own tune before analysis has been restored",
            Math.Abs(lastSample.Start - original - 3) < 1e-6 && MixUpdate.StillAutomatic(lastSample));
        Blend.All(saved, options.Blend);
        check("reblending before analysis keeps the saved samples", saved.Clips.Count(t => t.Sample is not null) == 3);
        Blend.All(mix, options.Blend);
        check("reapplying DJ Mix does not accumulate edits", mix.ToJson() == json);
        loaded.Clips[0].Tracks[2].Volume.Add(11, 0.6);
        Blend.All(loaded, new BlendOptions());
        check("Glide removes only generated loops, filter sweeps and voice moves after reload",
            loaded.Clips.All(t => t.Tracks.All(v => v.Loop is null) && t.FilterCurve.IsEmpty)
            && loaded.Clips.SelectMany(t => t.Tracks).SelectMany(t => t.Volume.Points).SequenceEqual([new CurvePoint(11, 0.6)]));

        var hand = Mix.FromJson(json);
        hand.Clips[3].Locked = true;
        hand.Clips[4].Gain = 0.7;
        Blend.All(hand, new BlendOptions());
        check("switching modes keeps both locked and hand-edited samples",
            hand.Clips.Count == 5 && hand.Clips[3].Locked && hand.Clips[4].Gain == 0.7);
        check("no insert for a solo tune or a second copy of the same song",
            AutoMix.Build([a], options).Clips.Count == 1 && AutoMix.Build([a, a.Copy()], options).Clips.Count == 2);
        Clip multi = Tune("2SID", new(1, 2, 3), chips: 2);
        multi.Analysis = multi.Analysis! with { Sections = new([new(0, 128, 120, 0, 1, new(4, 5, 6))]) };
        var local = AutoMix.Build([multi, b], options).Clips;
        check("section roles override global guesses and skip the shared sample track",
            local.Any(t => t.Sample is not null && t.File == multi.File && t.Tracks[3].Mute &&
                t.Tracks.Skip(4).Any(v => v.Loop is not null && !v.Mute))
            && DjMix.LoopVoice(local[0]) == 5 && local[0].Tracks[5].Loop is not null && local[0].Tracks[3].Loop is null);
        var stacked = AutoMix.Build([multi, Tune("second chip", new(1, 2, 3), chips: 2)], options).Clips;
        var support = stacked[0].FadeOut!;
        double middle = support.From + (support.To - support.From) * 0.42;
        check("matched extra SID parts overlap across the transition",
            stacked[0].Tracks[0].Volume.At(middle) > 0.4 &&
            stacked[1].Tracks[4].Volume.At(stacked[1].In + middle - support.From) > 0.4);
        var noBass = AutoMix.Build([a, b], options with { SwapBass = false }).Clips;
        check("optional EQ swap stays disabled", noBass.All(t => t.Bass.IsNeutral) && DjMix.LoopVoice(noBass[0]) == 2);
        var user = a.Copy();
        user.Tracks[1].Loop = new VoiceLoop(4, 6, 12);
        var edited = AutoMix.Build([user, b], options).Clips;
        check("a hand-set voice loop wins", edited[0].Tracks[1].Loop == user.Tracks[1].Loop && DjMix.LoopVoice(edited[0]) == 0);
        b.Transition = new TransitionSettings(4, TransitionShape.Linear, TransitionTempo.Match, false);
        check("an explicit transition wins over DJ Mix", DjMix.LoopVoice(AutoMix.Build([a, b], options).Clips[0]) == 0);
        b.Transition = null;
        var uncertain = a.Copy();
        uncertain.Analysis = uncertain.Analysis! with { Confidence = 0.2 };
        var fallback = AutoMix.Build([uncertain, b], options).Clips;
        check("a weak beat uses a timed fade without a guessed loop", fallback[0].FadeOut?.Timed is not null
            && fallback.Count == 2 && DjMix.LoopVoice(fallback[0]) == 0 && fallback[1].Start < MixPlan.EndOf(fallback[0]));
        var three = Tune("three", new(1, 2, 3), 90);
        var four = Tune("four", new(3, 3, 1));
        foreach (var pair in new[] { new[] { three, four }, new[] { four, three } })
        {
            var poly = AutoMix.Build(pair, options).Clips;
            check("three beats line up with four in either direction at native speed",
                poly[0].Bpm == pair[0].Bpm && poly[1].Bpm == pair[1].Bpm && poly.All(t => !t.ChangesTempo)
                && DjMix.LoopVoice(poly[0]) > 0 && Math.Abs(MixPlan.EndOf(poly[0]) - poly[1].Start - 32) < 0.001);
        }
        var limited = AutoMix.Build([a, Tune("fast", new(2, 2, 1), 150)], options with { MaxTempoPercent = 6 }).Clips;
        check("tempo limits still govern DJ transitions", limited[0].FadeOut?.Timed is not null && DjMix.LoopVoice(limited[0]) == 0);
        check("legacy modes do not insert voice loops", new[] { new AutoMixOptions(), new(MedianTempo: true), new(SmartTransitions: true) }
            .All(mode => AutoMix.Build(input, mode).Clips.All(t => DjMix.LoopVoice(t) == 0)));
    }
}
