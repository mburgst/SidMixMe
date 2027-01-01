using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class DjFigureChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static DjCell Line(int a, int b, int c, int d, byte height = 66) =>
            new(0x1111, 0, (ushort)((1 << a) | (1 << b) | (1 << c) | (1 << d)), height)
            { BeatNotes = (1UL << a) | (1UL << (12 + b)) | (1UL << (24 + c)) | (1UL << (36 + d)) };

        static DjPatterns Pattern(int length)
        {
            var cells = new DjCell[64 * 3];
            for (int i = 0; i < 64; i++)
            {
                int n = 4 * i;
                cells[3 * i] = Line(n % length, (n + 1) % length, (n + 2) % length, (n + 3) % length, 36);
                cells[3 * i + 1] = new(0x1111, 0x4444, 0, 0);
                cells[3 * i + 2] = Line(0, 0, 0, 0);
            }
            return new(3, cells, [.. Enumerable.Repeat((byte)100, 64)]) { MeasuredBeats = true };
        }

        check("compare whole cycles of 3, 4, 6 and 8 beats on an identical pulse",
            new[] { 3, 4, 6, 8 }.All(n => Pattern(n).LoopBeats(0, 1, 4, 16) == n) &&
            Pattern(6).LoopBeats(0, 1, 4, 5) == 4);
        var form = Pattern(1);
        for (int i = 0; i < 4; i++)
        {
            var line = Line(i, i + 1, i + 2, i + 3);
            form.Cells[i * 3 + 2] = form.Cells[(i + 8) * 3 + 2] = line;
        }
        Array.Clear(form.Cells, 12, 12);
        form.Cells[50] = form.Cells[56] = Line(0, 4, 7, 4);
        form.Cells[53] = form.Cells[59] = Line(2, 5, 9, 5);
        check("distinguish a returning four-bar phrase, a break, a repeated motif and a constant backing",
            form.Part(1) == DjPart.Refrain && form.Part(5) == DjPart.Break && form.Part(10) == DjPart.Refrain &&
            form.Part(17) == DjPart.Motif && form.Part(40) == DjPart.Main && form.Part(64) == DjPart.Main);

        static Clip Tune(string name, int length = 1)
        {
            var roles = new VoiceRoles(1, 2, 3);
            var sections = Enumerable.Range(0, 8).Select(i => new TuneSection(i * 16, i * 16 + 16,
                120, i * 16, 1, roles) { Energy = 0.8, Key = "Am" }).ToArray();
            return new()
            {
                File = name + ".sid", Title = name, Song = 1, Bpm = 120, Length = 128, Out = 128, Key = "Am",
                Tracks = [new(), new(), new(), new()],
                Analysis = new TuneAnalysis(120, 0, "Am", 0)
                { Confidence = 1, Roles = roles, MusicEnd = 128, Patterns = Pattern(length), Sections = new(sections) }
            };
        }

        var source = Tune("moving", 2);
        var lead = Tune("lead");
        var scan = lead.Analysis!.Patterns!;
        scan.Cells[2] = Line(0, 1, 0, 1);
        scan.Cells[5] = Line(1, 0, 1, 0);
        double? Fit(int bar) => DjMix.FigureFit(source, 1, 0, 2, 2, lead, 3, bar * 2, 2);
        check("the same pitch classes in reverse order clash against the moving bass", Fit(0) == 1 && Fit(1) == -1);
        lead.GridByHand = true;
        check("a manual grid disables the detected pitch timeline", Fit(0) == null);

        var six = Tune("six beats", 6);
        var hostile = Tune("clashing lead");
        for (int i = 0; i < 64; i++)
            hostile.Analysis!.Patterns!.Cells[i * 3 + 2] = Line(1, 1, 1, 1);
        bool drawn = DjMix.Draw(six, Tune("entry"), 0, 32, 0, 32, 16, true, out _);
        check("a measured six-beat bass is looped independently of the drum bar",
            drawn && six.Tracks[0].Loop is { From: 0, To: 3 } && six.Tracks[1].Loop is { From: 0, To: 4 });
        check("a common key cannot trigger a bass return against a clashing lead",
            DjMix.Draw(Tune("static"), hostile, 0, 32, 0, 32, 16, true, out var trade) && trade == null);

        var options = new AutoMixOptions(Bars: 16, DjMix: true) { Intensity = SampleIntensity.Creative };
        var mix = new Mix { Clips = AutoMix.Build([Tune("bass"), Tune("next")], options).Clips, Options = options };
        var a = mix.Clips[0];
        var b = mix.Clips[1];
        var pulse = a.Bass.Curve.Points.FirstOrDefault(p => p.Dj == DjSide.Exit && p.Value == 1);
        double at = pulse?.At + 0.5 ?? 0;
        double here = b.In + at - a.FadeOut!.From;
        check("return an earlier bass loop with both EQs and oscillator faders in agreement",
            pulse != null && a.Bass.At(at) == 1 && b.Bass.At(here) == 0 &&
            a.Tracks[0].Volume.At(at) == 1 && b.Tracks[0].Volume.At(here) == 0 &&
            a.Bass.At(at + 4) == 0 && b.Bass.At(here + 4) == 1);
        Clip[] Samples() => [.. mix.Clips.Where(c => c.Sample?.HostId == b.Id).OrderBy(c => c.Start)];
        var samples = Samples();
        check("Creative quotes the earlier bass in a later tune and finds independent inserts",
            samples.Length >= 3 && samples.Any(s => s.File == a.File && s.In == a.Tracks[0].Loop?.From &&
                s.Tracks[0].Loop?.To == a.Tracks[0].Loop?.To));
        var edit = samples[0];
        edit.Gain = 0.53;
        DjMix.ArrangeSamples(mix.Clips, options.Blend);
        var renewed = Samples();
        check("editing one sample leaves space for its siblings when replanning",
            renewed.Length == samples.Length && renewed.Any(s => s.Id == edit.Id && s.Gain == 0.53) &&
            renewed.Zip(renewed.Skip(1)).All(p => MixPlan.EndOf(p.First) + 3 <= p.Second.Start + 1e-6));
        Blend.All(mix, new BlendOptions());
        check("changing mode clears the generated bass trade", !a.Bass.Curve.Points.Concat(b.Bass.Curve.Points)
            .Any(p => p.Dj != DjSide.None));
    }
}
