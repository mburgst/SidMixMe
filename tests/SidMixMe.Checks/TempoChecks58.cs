using SidMixMe.Mixing;

internal static class TempoChecks58
{
    public static void Run(Action<string, bool> check)
    {
        static Clip Tune(double bpm, double start = 0) => new() { Bpm = bpm, Start = start, Length = 120, Out = 120 };
        var outgoing = Tune(94);
        var incoming = Tune(120, 120);
        var band = TempoMatch.Between(outgoing, incoming, 10)!.Value;
        var speeds = band.Speeds();
        check("94 and 120 BPM have a 4.6 BPM gap with 10 percent limits",
            !band.Shared && Math.Abs(band.High - 103.4) < 1e-8 && Math.Abs(band.Low - 108) < 1e-8 &&
            Math.Abs(speeds.Exit - 1.10) < 1e-8 && Math.Abs(speeds.Entry - 0.90) < 1e-8);
        check("the assistant compares half time and double time on the same axis",
            TempoMatch.Between(Tune(72), Tune(144), 10) is { Shared: true, Multiplier: 0.5 });
        var staged = new TransitionSettings(4, TransitionShape.Smooth, TransitionTempo.Staged, false);
        var handover = new Mix { Clips = [outgoing, incoming] };
        var cap = new BlendOptions(4, MaxTempoPercent: 10);
        check("staged tempo enters and leaves a short aligned overlap at the nearest allowed rates",
            Blend.Edit(handover, outgoing, incoming, staged, cap) != null &&
            outgoing.FadeOut is { Tempo: not null } ending && incoming.FadeIn is { Tempo: not null } beginning &&
            Math.Abs(outgoing.Tempo.At(ending.From) - 1.10) < 1e-8 &&
            Math.Abs(incoming.Tempo.At(beginning.To) - 0.90) < 1e-8 &&
            incoming.Tempo.At(incoming.Out) == 1 && outgoing.Tempo.At(0) == 1 &&
            Blend.Transitions(handover).Single().Kind == TransitionKind.Faded);
        var reopened = Mix.FromJson(handover.ToJson());
        check("staged handovers survive save and remain reversible",
            reopened.Clips[1].Transition == staged &&
            Blend.Edit(reopened, reopened.Clips[0], reopened.Clips[1], staged with { Tempo = TransitionTempo.Keep }, cap) != null &&
            reopened.Clips.All(c => c.Tempo.IsEmpty));
        outgoing = Tune(94);
        incoming = Tune(120, 120);
        outgoing.ProtectTempo = true;
        incoming.Directional = new(3, 5);
        var safe = new Mix { Clips = [outgoing, incoming] };
        check("protected and directional tempo policies constrain each side separately",
            Blend.Edit(safe, outgoing, incoming, staged, cap) != null && !outgoing.ChangesTempo &&
            Math.Abs(incoming.Tempo.At(incoming.In) - 0.97) < 1e-8);
        incoming.LockTransition = true;
        string frozen = safe.ToJson();
        check("a protected pair cannot be replaced with a tempo alternative",
            Blend.Edit(safe, outgoing, incoming, staged with { Bars = 1 }, cap) == null && safe.ToJson() == frozen);
        outgoing = Tune(94);
        incoming = Tune(120, 120);
        incoming.Tempo.Add(1, 0.98);
        incoming.Tempo.Add(6, 1);
        var points = incoming.Tempo.Points.ToArray();
        check("staged tempo preserves a manually drawn entry",
            Blend.Edit(new Mix { Clips = [outgoing, incoming] }, outgoing, incoming, staged, cap) != null &&
            incoming.Tempo.Points.SequenceEqual(points));
        var row = SetlistChoice.Of(incoming);
        incoming.Transition = null;
        check("a setlist handover policy changes the update identity", SetlistChoice.Of(incoming) != row);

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
