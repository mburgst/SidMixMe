using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class TransitionEditorChecks
{
    private static Clip Tune(double at, double? bpm = 120, double seconds = 100) =>
        new() { Title = "Transition test", Bpm = bpm, Start = at, Length = seconds, Out = seconds };

    public static void Run(Action<string, bool> check)
    {
        SmartTransitionChecks.Run(check);
        var library = TransitionPreset.BuiltIn.ToDictionary(p => p.Name, p => p.Settings);
        check("seven transition presets with individual length, tempo, fade and bass settings",
            library.Count == 7 && library["Smooth"].Bars == 8 && library["Quick"].Bars == 2 && library["Long Mix"].Bars == 16
            && library["DJ"] is { SwapBass: true, Tempo: TransitionTempo.Match } && library["Echo Out"].Shape == TransitionShape.EchoOut
            && library["Classic C64"] is { Bars: 1, Tempo: TransitionTempo.Original } && library["Hard Cut"].Shape == TransitionShape.HardCut);
        foreach (var (name, settings) in library)
        {
            Clip old = Tune(0), next = Tune(100), third = Tune(200, 125);
            var project = new Mix { Clips = [old, next, third] };
            Blend.All(project, new BlendOptions());
            bool ok = Blend.Edit(project, old, next, settings) is not null;
            var pair = Blend.Transitions(project)[0];
            bool cut = settings.Shape == TransitionShape.HardCut;
            double expected = cut ? 0 : settings.Bars * 2;
            Mix copy = Mix.FromJson(project.ToJson());
            Blend.All(copy, new BlendOptions(2, false));
            var rebuilt = Blend.Transitions(copy);
            check($"{name}: length, bass, beat and local choice survive reblending and save/load",
                ok && !pair.HasIssue && Math.Abs(old.Out - next.Start - expected) < 1e-6
                && rebuilt[0].Kind == pair.Kind && rebuilt[0].To.Transition == settings
                && rebuilt[0].To.FadeIn is { } incoming && next.FadeIn is { } first
                && Math.Abs(incoming.From - first.From) < 1e-6 && Math.Abs(incoming.To - first.To) < 1e-6
                && rebuilt[1].Kind == TransitionKind.Matched && Blend.Transitions(project)[1].Kind == TransitionKind.Matched
                && !old.Bass.Curve.IsEmpty == settings.SwapBass && (old.FadeOut?.Echo == true) == (name == "Echo Out"));
            if (name == "Smooth")
            {
                double midpoint = (old.Out + next.Start) / 2;
                double power = Math.Pow(old.Volume.At(midpoint), 2) + Math.Pow(next.Volume.At(midpoint - next.Start), 2);
                check("the smooth midpoint holds equal power", Math.Abs(power - 1) < 1e-6);
            }
        }

        Clip a = Tune(0, 115), b = Tune(101, 130);
        a.FirstBeat = 0.31;
        b.FirstBeat = 0.13;
        var mix = new Mix { Clips = [a, b] };
        Blend.Edit(mix, a, b, library["Hard Cut"]);
        check("hard cut aligns two actual beats and reports no false warning", Blend.Transitions(mix)[0] is { Kind: TransitionKind.HardCut, HasIssue: false }
            && Math.Abs(Beats.Snap(a, a.Out) - a.Out) < 1e-6 && Math.Abs(Beats.Snap(b, b.In) - b.In) < 1e-6 && MixPlan.EndOf(a) == b.Start);
        Blend.Edit(mix, a, b, library["Quick"]);
        check("a crossfade restores the hard cut's original entry trim", b.In == 0 && b.FadeIn!.From > b.In);
        a.Speed = 1.05;
        b.Speed = 0.95;
        a.SpeedByHand = b.SpeedByHand = true;
        Blend.Edit(mix, a, b, library["Classic C64"]);
        var ta = new TimeMap(a.Speed, a.Tempo);
        var tb = new TimeMap(b.Speed, b.Tempo);
        check("Classic C64 uses original speeds during the fade while preserving earlier and later manual speeds",
            Math.Abs(ta.TempoAt(a.Out - 0.5) - 1) < 1e-6 && Math.Abs(tb.TempoAt(b.In + 0.5) - 1) < 1e-6
            && Math.Abs(ta.TempoAt(5) - 1.05) < 1e-6 && Math.Abs(tb.TempoAt(60) - 0.95) < 1e-6);
        Blend.Edit(mix, a, b, new(3, TransitionShape.Linear, TransitionTempo.Keep, true));
        check("explicit free fades keep speeds, swap bass and need no warning",
            a.Tempo.IsEmpty && b.Tempo.IsEmpty && !a.Bass.Curve.IsEmpty && !b.Bass.Curve.IsEmpty
            && Blend.Transitions(mix)[0] is { Kind: TransitionKind.Faded, HasIssue: false });
        var snapshot = mix.ToJson();
        check("invalid presets are side-effect free", Blend.Edit(mix, a, b, library["Smooth"] with { Bars = 0 }) is null && mix.ToJson() == snapshot);
        b.Transition = library["Smooth"] with { Shape = (TransitionShape)666 };
        bool invalid = false;
        try { Mix.FromJson(mix.ToJson()); }
        catch (InvalidDataException) { invalid = true; }
        check("unknown crossfade shape is rejected", invalid);
        b.Transition = null;
        b.Bpm = null;
        Blend.Edit(mix, a, b, library["Hard Cut"]);
        check("hard cut makes a missing beat explicit", Blend.Transitions(mix)[0] is { Kind: TransitionKind.HardCut, HasIssue: true });
        Locks(check);
        Echo(check);
    }

    private static void Locks(Action<string, bool> check)
    {
        var mix = new Mix { Clips = [Tune(0), Tune(100), Tune(200), Tune(300), Tune(400), Tune(500)] };
        Blend.All(mix, new BlendOptions(2));
        Clip a = mix.Clips[0], b = mix.Clips[1], c = mix.Clips[2], d = mix.Clips[3], f = mix.Clips[5];
        d.LockTransition = true;
        f.Locked = true;
        string Fixed() => new Mix { Clips = [c, d, f] }.ToJson();
        string before = Fixed();
        bool blocked = Blend.Protected(mix).SetEquals([c, d, f])
            && Blend.Edit(mix, c, d, TransitionPreset.BuiltIn[0].Settings) is null
            && Blend.Between(mix, b, c, new BlendOptions(16)) is null;
        Blend.All(mix, new BlendOptions(8));
        Blend.Again(mix, d, new BlendOptions());
        Blend.ResetTempo(mix, [.. mix.Clips], new BlendOptions());
        check("a locked clip and both ends of a locked transition survive rebuilding and tempo reset",
            blocked && Fixed() == before && a.FadeOut is { } mark && Math.Abs(mark.To - mark.From - 16) < 1e-6);
    }

    private static void Echo(Action<string, bool> check)
    {
        // A single pulse before the end of a two-second fade. The last three
        // responses fall in the incoming tune, even on a seek into the tail.
        const int rate = Player.SampleRate;
        short[][] tracks = [.. Enumerable.Range(0, 4).Select(_ => new short[rate * 6])];
        Array.Fill(tracks[0], (short)16384, rate * 5 + rate * 3 / 4, rate / 100);
        tracks[0].CopyTo(tracks[3], 0); // The fourth track starts as the sum of all voices.
        var live = new LiveStems(tracks, [false], 6, rate);
        live.Advance([.. tracks.Select(t => t.Length)]);
        var sound = new ClipSound(new StemSet(live), false, true, 1, null);
        Clip a = Tune(0, seconds: 6), b = Tune(6, seconds: 6);
        b.Mute = true;
        var project = new Mix { Clips = [a, b] };
        Blend.Edit(project, a, b, new(1, TransitionShape.EchoOut, TransitionTempo.Match, false));
        var plan = MixPlan.Create(project, _ => sound);
        var samples = new float[rate * 5];
        new MixRenderer(rate).Render(plan, rate * 5, samples);
        float Peak(int tap) => samples[2 * (rate * 3 / 4 + 128 + rate / 2 * tap)];
        float[] tail = new float[1024];
        new MixRenderer(rate).Render(plan, rate * 7 + rate / 4, tail);
        check("echo is audible for three diminishing beats, including after a seek",
            Peak(0) > 0.03 && Math.Abs(Peak(1) / Peak(0) - 0.42) < 0.01 && Math.Abs(Peak(2) / Peak(1) - 0.5) < 0.01
            && Math.Abs(Peak(3) / Peak(2) - 0.5) < 0.01 && Math.Abs(Peak(3) - tail[256]) < 0.0001);
        Blend.Edit(project, a, b, new(1, TransitionShape.Linear, TransitionTempo.Match, false));
        new MixRenderer(rate).Render(MixPlan.Create(project, _ => sound), rate * 5, samples);
        check("ordinary fades do not retain the echo", Peak(0) > 0.03 && Peak(1) == 0 && Peak(2) == 0 && Peak(3) == 0);
    }
}
