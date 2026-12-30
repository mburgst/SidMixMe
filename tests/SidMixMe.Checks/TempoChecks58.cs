using SidMixMe.Mixing;

internal static class TempoChecks58
{
    public static void Run(Action<string, bool> check)
    {
        static Clip Tune(double bpm, double start = 0) => new() { Bpm = bpm, Start = start, Length = 120, Out = 120 };
        var a = Tune(94);
        var b = Tune(120, 120);
        var mix = new Mix { Clips = [a, b] };
        var policy = new BlendOptions(4, Tempo: MixTempo.Median);
        a.ProtectTempo = true;
        b.TempoLimit = 6;
        Blend.All(mix, policy);
        check("94 protected and 120 capped at 6% use a free fade even in an unlimited project",
            !a.ChangesTempo && Math.Abs(b.Speed - 0.94) < 1e-8 && b.FadeIn?.Timed?.Cause == FadeCause.TempoLimit
            && Blend.Transitions(mix).Single().Reason?.Contains("protected") == true);
        var restored = Mix.FromJson(mix.ToJson());
        check("per-tune protection, limit and the reason survive a project round trip",
            restored.Clips[0].ProtectTempo && restored.Clips[1].TempoLimit == 6
            && Blend.Transitions(restored).Single().Reason == Blend.Transitions(mix).Single().Reason);

        a = Tune(116);
        b = Tune(120, 120);
        a.ProtectTempo = true;
        b.TempoLimit = 6;
        mix = new Mix { Clips = [a, b] };
        Blend.All(mix, new BlendOptions(4));
        check("a protected tune can still match a flexible neighbour without drawing into its tempo",
            !a.ChangesTempo && a.Tempo.IsEmpty && b.FadeIn?.Tempo is not null &&
            Blend.Transitions(mix).Single().Kind == TransitionKind.Matched &&
            Math.Abs(b.Tempo.At(b.In) * 120 - 116) < 1e-6);
        check("the assistant identifies the automatic entry and the return to base tempo",
            TempoReading.At(b, b.In) is { Original: 120, Cause: "Automatic transition", Current: > 115.99 and < 116.01, Target: > 119.99 and < 120.01 });
        Blend.SetTempoPolicy(mix, b, true, 6, new());
        check("protecting a tune removes existing glides", b.ProtectTempo && !b.ChangesTempo && !a.ChangesTempo);

        a = Tune(118);
        b = Tune(120, 120);
        (b.Speed, b.SpeedByHand) = (0.99, true);
        Blend.SetDrift(b, 1.05);
        var manual = b.Tempo.Points.ToArray();
        mix = new Mix { Clips = [a, b] };
        Blend.All(mix, new BlendOptions(4));
        bool glided = Blend.HasAutomaticTempo(b);
        Blend.ResetAutomatic(mix, b, new());
        check("automatic reset restores the exact hand-drawn ramp and base speed in one aligned edit",
            glided && b.Speed == 0.99 && manual.SequenceEqual(b.Tempo.Points) && !Blend.HasAutomaticTempo(b)
            && Blend.Transitions(mix).Single().Kind == TransitionKind.Faded);

        a = Tune(120);
        b = Tune(120, 120);
        a.HotCues = [new(0, 100, "Out", 0, HotCueKind.MixOut), new(1, 108, "Drop", 1, HotCueKind.Drop)];
        b.HotCues = [new(0, 2, "Jump", 2, HotCueKind.Jump), new(1, 4, "Out", 3, HotCueKind.MixOut), new(2, 8, "Intro", 4, HotCueKind.MixIn)];
        a.Cues.Add(104);
        b.Cues.Add(6);
        check("preferred in and out cues win over generic cues, jumps and landmarks",
            Blend.SuggestPoints(a, b, 4) == (100d, 8d));
        mix = new Mix { Clips = [a, b] };
        Blend.All(mix, new BlendOptions(4));
        check("normal blending uses the same roles", a.FadeOut?.From == 100 && b.In == 8);
        a.HotCues = [new(0, 40, "Early exit", 0, HotCueKind.MixOut)];
        b.HotCues = [new(0, 75, "Late entry", 1, HotCueKind.MixIn)];
        check("roles can override the default half-tune rule", Blend.SuggestPoints(a, b, 4) == (40d, 75d));

        a = Tune(120);
        a.SetLoop(new TuneLoop(10, 20, 3));
        mix = new Mix { Clips = [a], Markers = [new(8, "Fixed", 0), new(33, "Repeat", 1, MarkerAnchor.At(a, 33))] };
        a.Start = 5;
        a.Speed = 1.1;
        mix.FollowMarkers();
        check("a marker follows the chosen repetition and playback speed without moving absolute markers",
            mix.Markers[0].At == 8 && Math.Abs(mix.Markers[1].At - 35) < 1e-8 && mix.Markers[1].Anchor?.Repeat == 2);
        a.SetLoop(null);
        a.Tempo.Add(0, 1);
        a.Tempo.Add(30, 1.2);
        restored = Mix.FromJson(mix.ToJson());
        double moved = restored.Markers[1].At;
        restored.Clips.Clear();
        restored.FollowMarkers();
        check("anchored markers follow ramps and fall back to project time on deletion",
            Math.Abs(moved - 5 - new TimeMap(a.Speed, a.Tempo).ToHeard(13)) < 1e-8
            && restored.Markers[1].Anchor is null && restored.Markers[1].At == moved);
    }
}
