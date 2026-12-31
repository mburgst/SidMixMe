using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class LoopSeamChecks
{
    private const int Rate = Player.SampleRate;

    public static void Run(Action<string, bool> check, string folder)
    {
        short[][] samples = [.. Enumerable.Range(0, 4).Select(_ => new short[2 * Rate])];
        StemSet Save(string name) => StemSet.Save(Path.Combine(folder, name + ".stems"),
            new StemData(samples, [false], 2, samples[0].Length));
        var clip = new Clip { Length = 2, Out = 2, Tracks = [new(), new(), new(), new()] };
        var loop = new TuneLoop(0.5, 1, 2) { CrossfadeMs = 12 };
        // Two voices with offset quiet windows. The muted one must not
        // influence a whole-tune search, but can be refined individually.
        for (int i = 0; i < 2; i++)
        {
            Array.Fill(samples[i], (short)-4096);
            Array.Fill(samples[i], (short)4096, 0, 3 * Rate / 4);
            foreach (int centre in new[] { Rate / 2, Rate })
                Array.Clear(samples[i], centre + (i == 0 ? 120 : -85) - 16, 32);
        }
        clip.Tracks[1].Mute = true;
        var audio = Save("seam-windows");
        var whole = LoopSeam.Refine(clip, audio, loop, -1, default);
        var voice = LoopSeam.Refine(clip, audio, loop, 1, default);
        check("seam refinement respects muted voices and finds independent PCM windows within 5 ms",
            whole.Frames == 120 && voice.Frames == -85 && whole.After < whole.Before && voice.After < voice.Before);
        check("refining both endpoints preserves the beat period, count and fade without editing the clip",
            Math.Abs(whole.Loop.To - whole.Loop.From - 0.5) < 1e-12 && whole.Loop is { Times: 2, CrossfadeMs: 12 } && clip.Loop is null);
        bool cancelled = false;
        try { LoopSeam.Refine(clip, audio, loop, -1, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check("seam refinement can be cancelled", cancelled);

        // A step from +1/8 to -1/8 exposes the crossfade envelope at a
        // known cut. In the exact render the jump is already in heard time.
        Array.Clear(samples[1]);
        Array.Fill(samples[0], (short)-4096);
        Array.Fill(samples[0], (short)4096, 3 * Rate / 4, samples[0].Length - 3 * Rate / 4);
        audio = Save("seam-source");
        foreach (bool exact in new[] { false, true })
        {
            if (exact)
            {
                Array.Fill(samples[0], (short)-4096);
                Array.Fill(samples[0], (short)4096, 0, Rate * 4 / 5);
                audio = Save("seam-keep-pitch");
            }
            foreach (bool single in new[] { false, true })
            {
                float[] Render(int? milliseconds, bool earlierVoice = false)
                {
                    var c = clip.Copy();
                    c.KeepPitch = exact;
                    c.Speed = exact ? 1.25 : 1;
                    if (single) c.Tracks[0].Loop = new VoiceLoop(0.5, 1, 1.5) { CrossfadeMs = milliseconds };
                    else c.SetLoop(loop with { CrossfadeMs = milliseconds });
                    if (earlierVoice) c.Tracks[0].Loop = new VoiceLoop(0.1, 0.2, 0.3) { CrossfadeMs = 0 };
                    var plan = MixPlan.Create(new Mix { Clips = [c] }, _ => new(audio, exact, true, 1, null));
                    float[] block = new float[2 * 1024];
                    new MixRenderer(Rate).Render(plan, exact ? Rate * 4 / 5 : Rate, block);
                    return block;
                }
                float[] hard = Render(0), legacy = Render(null), smooth = Render(20);
                string kind = (single ? "single-voice" : "whole-tune") + (exact ? " exact Keep Pitch" : " source");
                check(kind + " defaults preserve legacy seams and zero explicitly disables smoothing",
                    hard[2] < -0.12 && (exact ? legacy.SequenceEqual(hard) : legacy[2] > 0.12 && legacy[400] < -0.12));
                check(kind + " 20 ms fade spans render blocks and returns to the original PCM on time",
                    smooth[2] > 0.12 && Math.Abs(smooth[2 * 441]) < 0.001 && smooth[2 * 900] == hard[2 * 900]);
                if (!single)
                    check(kind + " fade is unchanged by an earlier voice loop with a hard cut",
                        Render(20, earlierVoice: true).SequenceEqual(smooth));
            }
        }
        clip.SetLoop(loop);
        clip.Tracks[0].Loop = new VoiceLoop(0.1, 0.2, 0.3) { CrossfadeMs = 0 };
        var project = new Mix { Clips = [clip] };
        var loaded = Mix.FromJson(project.ToJson()).Clips.Single();
        check("projects retain distinct tune and voice smoothing settings", loaded.Loop == loop && loaded.Tracks[0].Loop == clip.Tracks[0].Loop);
        clip.Loop = loop with { CrossfadeMs = 21 };
        bool rejected = false;
        try { Mix.FromJson(project.ToJson()); }
        catch (InvalidDataException) { rejected = true; }
        check("projects reject loop seams longer than 20 ms", rejected);
    }
}
