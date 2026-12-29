using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class SmartTransitionChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Source(double start, double bpm = 120, double confidence = 1) => new()
        {
            Start = start, Bpm = bpm, In = 0, Out = 100, Length = 100, Tracks = [new(), new(), new(), new()],
            Analysis = new TuneAnalysis(bpm, 0, "C", 0)
            {
                MusicEnd = 100, Entry = 2, Exit = 96, RhythmStart = 4, RhythmEnd = 98,
                Confidence = confidence, Roles = new VoiceRoles(2, 1, 3)
            }
        };
        var options = new BlendOptions(16, true, MaxTempoPercent: 10, SmartTransitions: true);
        var mix = new Mix { Clips = [Source(0, 94), Source(100), Source(200)] };
        Blend.All(mix, options);
        var pairs = Blend.Transitions(mix);
        check("94 → 120 → 120 at ±10% uses a brief free fade then a long match at original speed",
            pairs[0].To.FadeIn is { Timed.Cause: FadeCause.TempoLimit, Automatic.Shape: TransitionShape.Linear } left
            && left.To - left.From <= 3.001 && pairs[1].Kind == TransitionKind.Matched
            && pairs[1].To.FadeIn?.Automatic is { Bars: 16, Shape: TransitionShape.Smooth }
            && mix.Clips.All(c => !c.ChangesTempo && c.Transition is null));
        check("the proposal uses the measured rhythmic core and survives reopening",
            pairs[1].From.FadeOut?.From == 66 && pairs[1].To.In == 4 &&
            Mix.FromJson(mix.ToJson()).Clips[2].FadeIn?.Automatic == pairs[1].To.FadeIn?.Automatic);

        Clip a = Source(0, confidence: 0.4), b = Source(100);
        mix = new Mix { Clips = [a, b] };
        Blend.All(mix, options);
        check("a weak onset grid is left unsynchronised with a diagnostic",
            b.FadeIn?.Timed?.Cause == FadeCause.UncertainBeat && Blend.Transitions(mix)[0].Reason?.Contains("Uncertain") == true);
        a.GridByHand = true;
        Blend.All(mix, options);
        check("checking the grid manually overrides low confidence", Blend.Transitions(mix)[0].Kind == TransitionKind.Matched);
        var points = Blend.SuggestPoints(a, b, 4);
        check("a four-bar suggestion respects entry and exit", points == (90d, 4d));
        foreach (var tempo in Enum.GetValues<TransitionTempo>())
        {
            var setting = new TransitionSettings(4, TransitionShape.Linear, tempo, false, 72.127, 7.042);
            bool edited = Blend.Edit(mix, a, b, setting, options) is not null;
            Blend.All(mix, options);
            check($"{tempo}: millisecond points override auto, survive a reblend and keep both fades aligned",
                edited && a.FadeOut is { } exit && b.FadeIn is { } entry && entry.Automatic is null
                && Math.Abs(exit.From - 72.127) < 1e-6 && Math.Abs(entry.From - 7.042) < 1e-6
                && Math.Abs(b.Start - 72.127) < 1e-6 && Math.Abs(b.In - 7.042) < 1e-6
                && Blend.Transitions(mix)[0].Kind != TransitionKind.Manual);
        }
        var cut = new TransitionSettings(1, TransitionShape.HardCut, TransitionTempo.Keep, false, 64.555, 3.333);
        check("a manual hard cut honours both off-grid points", Blend.Edit(mix, a, b, cut) is not null
            && a.Out == 64.555 && b.In == 3.333 && Math.Abs(MixPlan.EndOf(a) - b.Start) < 1e-6);
        string before = mix.ToJson();
        check("an impossible marker is rejected without touching either clip",
            Blend.Edit(mix, a, b, cut with { MixIn = 152 }) is null && before == mix.ToJson());
        Blend.Edit(mix, a, b, null, new BlendOptions());
        check("resetting both markers restores the original ranges", a.Out == 100 && b.In == 0);

        // A deterministic, silent carrier lets us inspect the exact path used for
        // live playback, audition, and export without recording an external tune.
        short[][] samples = [.. Enumerable.Range(0, 4).Select(_ => new short[4096])];
        var carrier = new LiveStems(samples, [false], 1, 4096);
        carrier.Advance([4096, 4096, 4096, 4096]);
        var sound = new ClipSound(new StemSet(carrier), false, true, 1, null);
        a.Volume.Add(95, 0.75);
        b.Tracks[0].Volume.Add(1, 0.5);
        foreach (var mode in Enum.GetValues<VoiceTransition>().Where(m => m != VoiceTransition.Off))
        {
            var settings = new TransitionSettings(4, TransitionShape.Linear, TransitionTempo.Match, false, Voices: mode);
            bool edited = Blend.Edit(mix, a, b, settings, options) is not null;
            Mix copy = Mix.FromJson(mix.ToJson());
            var plan = MixPlan.Create(copy, _ => sound);
            var (outgoing, incoming) = (plan.Clips[0], plan.Clips[1]);
            double Enter(int track, double t) => incoming.GainAt(incoming.Tracks[track], t * 8);
            double Leave(int track, double t) => outgoing.GainAt(outgoing.Tracks[track], 92 + t * 8);
            bool correct = mode switch
            {
                VoiceTransition.BassFirst => Enter(1, 0.25) > 0.7 && Enter(2, 0.25) == 0,
                VoiceTransition.DrumsOnly => Leave(0, 0.5) > 0.7 && Leave(1, 0.5) == 0,
                VoiceTransition.MelodySwap => Enter(2, 0.4) == 0 && Enter(2, 0.6) > 0.99 && Enter(1, 0.4) > 0,
                VoiceTransition.VoiceByVoice => Enter(0, 0.5) == 0.5 && Enter(2, 0.5) == 0 && Enter(1, 0.5) > 0.4,
                VoiceTransition.Breakdown => Enter(0, 0.5) < 1e-6 && Leave(2, 0.5) < 1e-6,
                VoiceTransition.FilterSweep => outgoing.UsesFilter && incoming.UsesFilter
                    && EffectSettings.Of(outgoing.Clip, 96).Filter > 0.4 && EffectSettings.Of(incoming.Clip, 4).Filter < -0.4,
                _ => false
            };
            check($"{mode}: resolved oscillator roles and effects travel with the mix",
                edited && correct && copy.Clips[1].Transition == settings && b.Tracks[0].Volume.At(1) == 0.5);
        }
        a.Bass.Curve.Add(95, 0.8);
        b.Bass.Curve.Add(1, 0.6);
        var user = new TransitionSettings(4, TransitionShape.Mixer, TransitionTempo.Match, false, Voices: VoiceTransition.DrumsOnly,
            OutVoice: 3, InVoice: 2);
        Blend.Edit(mix, a, b, user, options);
        check("manual assignments override the automatic instrument roles",
            a.FadeOut?.Voice?.Voice == 3 && b.FadeIn?.Voice?.Voice == 2 && !a.UsesFilter && !b.UsesFilter);
        check("replacing a fade without bass swap keeps both manual bass curves",
            a.Bass.Curve.At(95) == 0.8 && b.Bass.Curve.At(1) == 0.6);
    }
}
