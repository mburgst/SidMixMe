using System.Diagnostics;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

/// <summary>Checks the timeline with two small tunes assembled here: a steady tone and a beat.</summary>
internal static class MixChecks
{
    private const int Rate = Player.SampleRate;
    private const double ToneHz = 0x1d45 * 985248.6 / (1 << 24);
    private static int _failures;

    /// <param name="keep">A folder for the FLAC files, to try other programs on them.</param>
    public static async Task<int> Run(string? keep = null)
    {
        string folder = AppFolders.Data;
        {
            Times();
            Tempos(NewClip("none", 120));
            TransitionChecks.Run(Check);
            UpdateChecks.Run(Check);
            PlanChecks.Run(Check);
            DjMixChecks.Run(Check);
            await DjChecks515.Audio(Check, folder);
            TempoCacheChecks516.Run(Check, folder);
            PlanningChecks512.Run(Check);
            ReviewChecks.Run(Check);
            EditingChecks57.Run(Check);
            PatternChecks.Run(Check);
            EditingChecks59.Run(Check);
            StudioChecks510.Run(Check);
            BridgeRepairChecks.Run(Check);
            Pieces();
            Effects();
            Quality();
            AudioChecks.Run(Check, folder);
            PlaybackLoopChecks.Run(Check);
            FileChecks.Run(Check, keep);
            string tone = Path.Combine(folder, "tone.sid"), beat = Path.Combine(folder, "beat.sid");
            File.WriteAllBytes(tone, Tune(beat: false));
            File.WriteAllBytes(beat, Tune(beat: true));
            using var stems = new StemService(C64Roms.None, Rate);
            await AnalysisChecks.Run(Check, folder, stems);
            await Sound(stems, tone);
            await Beats(stems, beat);
            await Loops(stems, beat);
            await Trimmed(stems, beat);
            Keys();
            string slower = Path.Combine(folder, "slower.sid");
            File.WriteAllBytes(slower, Tune(beat: true, frames: 28));
            await Blends(stems, beat, slower);
            await Export(stems, tone, Path.Combine(folder, "mix.wav"));
            VariantChecks510.Run(Check, folder);
        }
        Console.WriteLine(_failures == 0 ? "All checks passed." : $"{_failures} failed.");
        return _failures == 0 ? 0 : 1;
    }

    private static void Times()
    {
        var curve = new Curve();
        curve.Add(2, 1);
        curve.Add(6, 1.5);
        curve.Add(9, 0.8);
        var map = new TimeMap(1.1, curve);
        double sum = 0, worst = 0, worstBack = 0;
        const double Step = 0.0001;
        for (int i = 0; i < 120000; i++)
        {
            double at = i * Step;
            if (i % 1000 == 0)
            {
                worst = Math.Max(worst, Math.Abs(map.ToHeard(at) - sum));
                worstBack = Math.Max(worstBack, Math.Abs(map.ToArranged(map.ToHeard(at)) - at));
            }
            sum += Step / (1.1 * curve.At(at + Step / 2));
        }
        Check($"tempo curve equals its integral (off by {worst:E1} s)", worst < 1e-6);
        Check($"and back again (off by {worstBack:E1} s)", worstBack < 1e-9);
    }

    private static void Pieces()
    {
        var clip = new Clip { Length = 10, Loop = new TuneLoop(2, 4, 3) };
        clip.Out = clip.ArrangedLength;
        Piece[] tune = Arrangement.Of(clip, null);
        Check("a tune loop is written out", tune.SequenceEqual([new Piece(0, 4, 0), new Piece(4, 6, 2), new Piece(6, 14, 2)]));
        clip.Loop = null;
        clip.Out = 14;
        Piece[] voice = Arrangement.Of(clip, new VoiceLoop(1, 3, 12));
        bool fits = true;
        for (double at = 0.05; at < 14; at += 0.1)
        {
            double expected = at < 3 ? at : at < 12 ? 1 + (at - 1) % 2 : -1;
            Piece piece = voice.First(p => at < p.To);
            fits &= Math.Abs((piece.Source < 0 ? -1 : piece.Source + at - piece.From) - expected) < 1e-9;
        }
        Check("a voice loop runs on past the end of the tune", fits && voice[^1].To == 14);
    }

    private static void Effects()
    {
        var open = new EffectSettings(1, 1, 1, 0);
        double[] tones = [50, 120, 250, 500, 1000, 2500, 5000, 10000];
        double worst = tones.Max(hz => Math.Abs(Response(open, true, hz)));
        Check($"equaliser, all bands open: flat within {worst:F3} dB", worst < 0.02);
        double bass = Response(open with { Bass = 0 }, true, 60), mid = Response(open with { Bass = 0 }, true, 1000);
        Check($"bass out: 60 Hz {bass:F0} dB, 1 kHz {mid:F2} dB", bass < -45 && Math.Abs(mid) < 0.2);
        double middle = Response(open with { Mid = 0 }, true, 800), below = Response(open with { Mid = 0 }, true, 60);
        Check($"mid out: 800 Hz {middle:F0} dB, 60 Hz {below:F2} dB", middle < -25 && Math.Abs(below) < 0.2);
        double treble = Response(open with { Treble = 0 }, true, 10000), under = Response(open with { Treble = 0 }, true, 500);
        Check($"treble out: 10 kHz {treble:F0} dB, 500 Hz {under:F2} dB", treble < -45 && Math.Abs(under) < 0.2);
        double boost = Response(open with { Bass = 2 }, true, 60);
        Check($"bass at 200 %: {boost:F2} dB", Math.Abs(boost - 6.02) < 0.2);
        double cut = ClipEffects.CutOff(-0.6), over = Response(open with { Filter = -0.6 }, false, cut * 4), kept = Response(open with { Filter = -0.6 }, false, cut / 4);
        Check($"filter down to {cut:F0} Hz: two octaves above {over:F0} dB, below {kept:F1} dB", over < -40 && Math.Abs(kept) < 1);
        cut = ClipEffects.CutOff(0.6);
        (over, kept) = (Response(open with { Filter = 0.6 }, false, cut / 4), Response(open with { Filter = 0.6 }, false, cut * 4));
        Check($"filter up to {cut:F0} Hz: two octaves below {over:F0} dB, above {kept:F1} dB", over < -40 && Math.Abs(kept) < 1);

        // Everything torn from one end to the other: a 200 Hz tone must not click, that
        // is, jump from sample to sample much more than it does by itself.
        var effects = new ClipEffects(Rate);
        EffectSettings now = open;
        var random = new Random(1);
        EffectSettings target = open;
        double last = 0, jump = 0, most = 0;
        var block = new float[128];
        for (int n = 0; n < 4 * Rate / 64; n++)
        {
            if (n % 40 == 0) target = new(random.Next(2), random.Next(2), random.Next(2), random.Next(-1, 2));
            for (int i = 0; i < 64; i++) block[i * 2] = block[i * 2 + 1] = (float)(0.5 * Math.Sin(2 * Math.PI * 200 * (n * 64 + i) / Rate));
            EffectSettings next = now.Toward(target, 64.0 / Rate);
            effects.Process(block, now, next, n / 300 % 2 == 0);
            now = next;
            for (int i = 0; i < 64; i++)
            {
                if (n + i > 0) jump = Math.Max(jump, Math.Abs(block[i * 2] - last));
                last = block[i * 2];
                most = Math.Max(most, Math.Abs(last));
            }
        }
        double own = 0.5 * 2 * Math.PI * 200 / Rate;
        Check($"knobs torn about: no jump beyond {jump / own:F1} times the tone's own, peak {most:F2}", jump < 3 * own && most < 1.2);

        var clock = Stopwatch.StartNew();
        for (int n = 0; n < 20 * Rate / 64; n++) effects.Process(block, target with { Filter = 0.5 }, target with { Filter = 0.5 }, true);
        Console.WriteLine($"      effects run at {20 / clock.Elapsed.TotalSeconds:F0} times real time");
        Check("a clip without effects uses none", new Clip() is { UsesEqualiser: false, UsesFilter: false });
    }

    private static double Tone(float[] mono, double hz)
    {
        double sin = 0, cos = 0;
        int from = (int)(3.2 * Rate), count = Rate;
        for (int i = 0; i < count; i++)
        {
            double window = 1 - Math.Cos(2 * Math.PI * i / count), angle = 2 * Math.PI * hz * i / Rate;
            sin += mono[from + i] * Math.Sin(angle) * window;
            cos += mono[from + i] * Math.Cos(angle) * window;
        }
        return Math.Sqrt(sin * sin + cos * cos) * 2 / count;
    }

    /// <summary>How much louder a tone comes out, in dB.</summary>
    private static double Response(EffectSettings settings, bool equaliser, double hz)
    {
        var effects = new ClipEffects(Rate);
        var block = new float[128];
        double sin = 0, cos = 0;
        int counted = 0;
        for (int n = 0; n < 2 * Rate / 64; n++)
        {
            for (int i = 0; i < 64; i++) block[i * 2] = block[i * 2 + 1] = (float)(0.5 * Math.Sin(2 * Math.PI * hz * (n * 64 + i) / Rate));
            effects.Process(block, settings, settings, equaliser);
            // The second half, a whole second: whole periods of whole frequencies.
            for (int i = 0; i < 64; i++)
            {
                int at = n * 64 + i;
                if (at < Rate / 2 || at >= Rate / 2 + Rate) continue;
                sin += block[i * 2 + 1] * Math.Sin(2 * Math.PI * hz * at / Rate);
                cos += block[i * 2 + 1] * Math.Cos(2 * Math.PI * hz * at / Rate);
                counted++;
            }
        }
        return 20 * Math.Log10(Math.Sqrt(sin * sin + cos * cos) * 2 / counted / 0.5 + 1e-9);
    }

    private static async Task Sound(StemService stems, string file)
    {
        Clip clip = NewClip(file, 4);
        clip.Start = 1;
        var mix = new Mix { Clips = [clip] };
        await stems.Finish(mix.Clips, null, default);
        float[] plain = Render(MixPlan.Create(mix, stems), 5.2);
        Check("silence before the clip and after it", plain[..(int)(0.999 * Rate)].All(s => s == 0) && plain[(int)(5.001 * Rate)..].All(s => s == 0));
        Pitch("original", plain, 2, 4.5, ToneHz);

        clip.Tracks[0].Mute = true;
        Check("muted voice is silent", Render(MixPlan.Create(mix, stems), 5)[(2 * Rate)..].Max(Math.Abs) < 0.003);
        clip.Tracks[0].Mute = false;
        clip.Tracks[1].Solo = true;
        Check("solo of another voice is silent too", Render(MixPlan.Create(mix, stems), 5)[(2 * Rate)..].Max(Math.Abs) < 0.003);
        clip.Tracks[1].Solo = false;

        clip.Volume.Add(1, 1);
        clip.Volume.Add(3, 0);
        float[] faded = Render(MixPlan.Create(mix, stems), 5);
        double half = Level(faded, 2.95, 3.05) / Level(plain, 2.95, 3.05);
        Check($"half way down the fade: {half:F3}", Math.Abs(half - 0.5) < 0.01);
        clip.Volume = new Curve();

        // Through the whole mixer: the tone is a middle one, so the bass band does not
        // hold it, the mid band does, and a filter closing on it takes it away.
        double Against(double from, double to) => 20 * Math.Log10(Level(Render(MixPlan.Create(mix, stems), 5), from, to) / Level(plain, from, to) + 1e-9);
        clip.Mid.Gain = 0.5;
        clip.Bass.Gain = 0.5;
        clip.Treble.Gain = 0.5;
        double halved = Against(2, 4.5);
        Check($"all three bands at half: {halved:F2} dB", Math.Abs(halved + 6.02) < 0.1);
        (clip.Bass, clip.Mid, clip.Treble) = (new Band(), new Band(), new Band());
        clip.FilterCurve.Add(1, 0);
        clip.FilterCurve.Add(2, -1);
        // The tone itself, not the level: the chip's constant offset passes a low-pass.
        double before = Against(1.3, 1.9);
        double after = 20 * Math.Log10(Tone(Render(MixPlan.Create(mix, stems), 5), ToneHz) / Tone(plain, ToneHz));
        Check($"filter curve: {before:F2} dB before it, {after:F0} dB behind it", Math.Abs(before) < 0.1 && after < -50);
        clip.FilterCurve = new Curve();
        Check("effects taken out again: the same samples as before", Render(MixPlan.Create(mix, stems), 5.2).SequenceEqual(plain));

        clip.Speed = 1.25;
        clip.KeepPitch = false;
        Pitch("turntable, 25 % faster", Render(MixPlan.Create(mix, stems), 4), 2, 4, ToneHz * 1.25);
        clip.KeepPitch = true;
        ClipSound original = stems.Get(new Clip { File = clip.File, Song = clip.Song, Length = clip.Length });
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 6; i++)
            Render(MixPlan.Create(mix, _ => original with { IsFinal = false }), 4);
        clock.Restart();
        float[] stretched = Render(MixPlan.Create(mix, _ => original with { IsFinal = false }), 4);
        Console.WriteLine($"      stretching runs at {4 / clock.Elapsed.TotalSeconds:F0} times real time");
        Pitch("stretched preview, 25 % faster", stretched, 2, 4, ToneHz);
        Check($"the preview keeps its level ({Level(stretched, 2, 4) / Level(plain, 2, 4):F3})", Math.Abs(Level(stretched, 2, 4) / Level(plain, 2, 4) - 1) < 0.03);
        // The same with a filter and a tempo curve on top, begun anywhere in the clip.
        clip.FilterCurve.Add(0, 0);
        clip.FilterCurve.Add(2.4, -0.82);
        clip.FilterCurve.Add(4, 0);
        clip.Tempo.Add(0, 1);
        clip.Tempo.Add(3, 1.2);
        clip.Tempo.Add(4, 1);
        MixPlan swept = MixPlan.Create(mix, _ => original with { IsFinal = false });
        int bad = 0, silent = 0;
        for (int begin = 0; begin < 60; begin++)
        {
            var renderer = new MixRenderer(Rate);
            var block = new float[1024];
            float peak = 0;
            for (int n = 0; n < 40; n++)
            {
                renderer.Render(swept, (long)((1.3 + begin * 0.03) * Rate) + n * 512, block);
                bad += block.Count(v => !float.IsFinite(v));
                peak = Math.Max(peak, block.Max(Math.Abs));
            }
            if (!(peak > 0.005)) silent++;
        }
        Check($"filter on a stretched preview: {bad} invalid samples, silent {silent} times of 60", bad == 0 && silent == 0);
        (clip.FilterCurve, clip.Tempo) = (new Curve(), new Curve());

        await stems.Finish(mix.Clips, null, default);
        Check("the exact rendering replaces the preview", stems.Get(clip).IsExact);
        Pitch("exact, 25 % faster", Render(MixPlan.Create(mix, stems), 4), 2, 4, ToneHz);
        Check($"it ends after {MixPlan.EndOf(clip) - 1:F3} s", Math.Abs(MixPlan.EndOf(clip) - 4.2) < 1e-9);

        clip.Speed = 1;
        clip.Semitones = 2;
        await stems.Finish(mix.Clips, null, default);
        Pitch("two semitones up", Render(MixPlan.Create(mix, stems), 5), 2, 4.5, ToneHz * Math.Pow(2, 2 / 12.0));
    }

    private static async Task Beats(StemService stems, string file)
    {
        SidRecording recording = await stems.Record(file, 1, 30);
        TuneAnalysis found = TuneAnalysis.Of(recording);
        double expected = 60 / (24 * 63 * 312 / 985248.6);
        Check($"beat found: {found.Bpm:F3} BPM, expected {expected:F3}", found.Bpm is double bpm && Math.Abs(bpm - expected) < 0.02);
        Check($"key found: {found.Key}", found.Key is "A" or "Am");

        // This tune falls for the bug in the envelopes: every note opens up to 33 ms late. And as many
        // players do it, the waveform may follow the gate, here by 40 ms.
        SidRecording late = recording.With([.. recording.Writes.SelectMany(w => w.Register == 4 && w.Value == 0x11
            ? new[] { w with { Value = 0x09 }, w with { Cycle = w.Cycle + (long)(0.04 * recording.CpuHz) } } : [w])], recording.EndCycle);
        double soon = found.AsHeard(recording).FirstBeat - found.FirstBeat, later = TuneAnalysis.Of(late).AsHeard(late).FirstBeat - found.FirstBeat;
        short[] sound = recording.Render(0, 1, Rate);
        int note = (int)((found.FirstBeat + 8 * 60 / expected) * Rate);
        int loudest = sound.AsSpan(note + Rate / 10, Rate / 50).ToArray().Max(s => Math.Abs((int)s));
        double opened = Enumerable.Range(note, Rate / 10).First(i => Math.Abs((int)sound[i]) > loudest / 2 && i > note + Rate / 100) - note;
        Check($"the beat is where it is heard, {soon * 1000:F0} ms behind the gate (reSIDfp opens the note after {opened * 1000 / Rate:F0} ms), {later * 1000:F0} ms with 40 ms of silence",
            // A rise counts from its beginning, a little before half the loudness, and in all tunes alike.
            opened / Rate - soon is > 0 and < 0.009 && 0.04 - later is > 0 and < 0.009);
    }

    /// <summary>What was cut off is not rendered at a new tempo, until it is wanted.</summary>
    private static async Task Trimmed(StemService stems, string file)
    {
        Clip clip = NewClip(file, 90);
        clip.Speed = 1.1;
        var mix = new Mix { Clips = [clip] };
        clip.Out = 40;
        await stems.Finish(mix.Clips, null, default);
        double seconds = stems.Get(clip).Sound!.Seconds;
        float[] part = Render(MixPlan.Create(mix, stems), 36);
        Check($"a tune cut to 40 of 90 s is rendered to {seconds * 1.1:F0} s", Math.Abs(seconds * 1.1 - 60) < 0.1);
        clip.Out = 30;
        Check("cut shorter, there is nothing to do", stems.Get(clip).IsFinal);
        clip.Out = 90;
        Check("made longer, the preview plays meanwhile", stems.Get(clip) is { IsFinal: false, Sound: not null });
        await stems.Finish(mix.Clips, null, default);
        Check("then all of it is there", Math.Abs(stems.Get(clip).Sound!.Seconds * 1.1 - 90) < 0.1);
        float[] whole = Render(MixPlan.Create(mix, stems), 36);
        clip.Out = 75;
        Check("cut a little, the longer one is used", stems.Get(clip).IsFinal && Math.Abs(stems.Get(clip).Sound!.Seconds * 1.1 - 90) < 0.1);
        // The resampler's rate is measured on the length, so the two differ by a hair.
        double difference = 20 * Math.Log10(Math.Sqrt(part.Zip(whole, (x, y) => (double)(x - y) * (x - y)).Average()) / Level(whole, 1, 35) + 1e-9);
        Check($"and sounds the same ({difference:F0} dB)", difference < -40);
    }

    private static void Keys()
    {
        // Notes between the beats must not draw the beat aside, wherever most of them are.
        foreach (int[] places in new int[][] { [0, 2, 3], [0, 3], [0, 0, 1, 2], [0, 1, 2, 3] })
        {
            List<double> onsets = [.. Enumerable.Range(0, 120).SelectMany(beat => places.Select(place => 0.3 + (beat + place / 4.0) * 0.48))];
            (double? bpm, double first) = TuneAnalysis.Beat(onsets);
            Check($"notes on the quarters {string.Join(", ", places)} of a beat: {bpm:F2} BPM, first beat {(first - 0.3) * 1000:+0.0;-0.0;0} ms off", Math.Abs(bpm - 125 ?? 1) < 0.02 && Math.Abs(first - 0.3) < 0.003);
        }
        Check("keys: same, relative and a fifth apart fit, others do not",
            MusicKey.Distance("Am", "Am") == 0 && MusicKey.Distance("Am", "C") == 1 && MusicKey.Distance("Am", "Em") == 2 && MusicKey.Distance("Am", "Dm") == 2
            && MusicKey.Distance("Am", "F") == 3 && !MusicKey.Fits("Am", "D") && MusicKey.Distance("B", "F#") == 2 && MusicKey.Distance("F", "C") == 2 && !MusicKey.Fits("Am", "A") && !MusicKey.Fits("C", "C#") && !MusicKey.Fits("C", null));
        string[] keys = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
        keys = [.. keys, .. keys.Select(k => k + "m")];
        double most = 0;
        bool all = true;
        foreach (string a in keys)
            foreach (string b in keys)
            {
                var clip = new Clip { Key = a, Tuning = 0.2 };
                var other = new Clip { Key = b, Tuning = -0.1, Semitones = 1 };
                clip.Semitones = MusicKey.PitchToFit(clip, other) ?? 99;
                all &= MusicKey.Fits(MusicKey.OfClip(clip), MusicKey.OfClip(other)) && Math.Abs(clip.Semitones - Math.Round(clip.Semitones) + 0.3) < 1e-6;
                most = Math.Max(most, Math.Abs(clip.Semitones));
            }
        Check($"any key can be made to fit any other, by {most:F1} semitones at most", all && most < 3);
        var turntable = new Clip { Key = "Am", KeepPitch = false, Speed = Math.Pow(2, 1 / 12.0) };
        Check("on a turntable the tempo's own shift counts", Math.Abs(MusicKey.PitchToFit(turntable, new Clip { Key = "Am" })!.Value + 1) < 0.01);
    }

    /// <summary>Two tunes of different tempo, the first getting faster while it hands over.</summary>
    private static async Task Blends(StemService stems, string first, string second)
    {
        async Task<Clip> Known(string file, double start)
        {
            Clip clip = NewClip(file, 60);
            TuneAnalysis found = TuneAnalysis.Of(await stems.Record(file, 1, 60));
            (clip.Bpm, clip.FirstBeat, clip.Key, clip.Start) = (found.Bpm, found.FirstBeat, found.Key, start);
            return clip;
        }
        Clip a = await Known(first, 0), b = await Known(second, 55), c = await Known(first, 110);
        a.Title = "first"; b.Title = "second"; c.Title = "third";
        Check($"the first note is beat 0 (at {a.FirstBeat:F3} s)", Math.Abs(a.FirstBeat) < 0.05);
        a.Tempo.Add(0, 1);
        a.Tempo.Add(50, 1);
        a.Tempo.Add(60, 1.1);
        var mix = new Mix { Clips = [a, b, c] };
        double gap = c.Start - MixPlan.EndOf(b);
        var options = new BlendOptions(4, SwapBass: true);
        string? done = Blend.Between(mix, a, b, options);
        Console.WriteLine($"      {done}");
        Check("blended over 4 bars", done?.StartsWith("4 bars") == true && b.Lane != a.Lane && a.FadeOut is not null && b.FadeIn is not null);
        if (done is null)
            return;
        Check("the tune behind moves along", Math.Abs(c.Start - MixPlan.EndOf(b) - gap) < 1e-6);
        double Number(Clip clip, double at) => (clip.ToTune(at) - clip.FirstBeat) * clip.Bpm!.Value / 60;
        double from = Number(a, a.FadeOut!.From), to = Number(b, b.FadeIn!.From);
        Check($"bar on bar (beat {from:F3} on beat {to:F3})", Math.Abs(from / 4 - Math.Round(from / 4)) < 1e-3 && Math.Abs(to) < 1e-3);
        double middle = (a.FadeOut.From + a.FadeOut.To) / 2;
        Check("volumes and basses change over", a.Volume.At(middle) == 1 && a.Volume.At(a.Out) == 0 && b.Volume.At(b.FadeIn.From) == 0 && b.Volume.At(b.FadeIn.To) == 1
            && a.Bass.Curve.At(a.Out) == 0 && b.Bass.Curve.At(b.FadeIn.From) == 0 && b.Bass.Curve.At(b.FadeIn.To) == 1);

        // What counts is the sound: each alone at full volume, struck at the same time?
        async Task<double[]> Heard(Clip clip)
        {
            Clip alone = clip.Copy();
            (alone.Volume, alone.Bass) = (new Curve(), new Band());
            var single = new Mix { Clips = [alone] };
            await stems.Finish(single.Clips, null, default);
            double seconds = MixPlan.EndOf(a);
            return [.. Attacks(Render(MixPlan.Create(single, stems), seconds)).Where(t => t > b.Start + 0.3)];
        }
        double[] beatsA = await Heard(a), beatsB = await Heard(b);
        double off = beatsA.Max(t => beatsB.Min(u => Math.Abs(u - t)));
        Check($"{beatsA.Length} beats of one and {beatsB.Length} of the other fall together within {off * 1000:F1} ms, although the tempo changes", beatsA.Length is >= 14 and <= 16 && Math.Abs(beatsA.Length - beatsB.Length) <= 1 && off < 0.012);

        string once = Rounded(mix);
        Blend.Between(mix, a, b, options);
        Check("blending again changes nothing", Rounded(mix) == once);
        Blend.Between(mix, a, b, options with { Bars = 8 });
        Check("nor do 8 bars tried in between", b.FadeIn!.To > 15 && Blend.Between(mix, a, b, options) is not null && Rounded(mix) == once);

        // Cues say where to leave and where to come in.
        double beat = 60 / a.Bpm!.Value;
        a.Cues.Add(a.FirstBeat + 80 * beat);
        b.Cues.Add(b.FirstBeat + 6 * 60 / b.Bpm!.Value);
        Blend.Between(mix, a, b, options);
        Check($"from cue to cue (beat {Number(a, a.FadeOut!.From):F2} on beat {Number(b, b.In):F2})",
            Math.Abs(Number(a, a.FadeOut.From) - 80) < 1e-3 && Math.Abs(Number(b, b.In) - 6) < 1e-3 && Math.Abs(b.Start - (a.Start + new TimeMap(a.Speed, a.Tempo).ToHeard(a.FadeOut.From))) < 1e-6);
        Check("the whole mix at once", Blend.All(mix, options) == 2 && b.FadeOut is not null && c.FadeIn is not null && b.FadeOut.From >= b.FadeIn!.To);
        Check("saved and loaded with cues", Mix.FromJson(mix.ToJson()).ToJson() == mix.ToJson());

        Clip unknown = NewClip(first, 20);
        (unknown.Start, unknown.Title) = (200, "unknown");
        mix.Clips.Add(unknown);
        Check("without a beat it is a plain crossfade", Blend.Between(mix, c, unknown, options)?.Contains("only faded") == true && Math.Abs(MixPlan.EndOf(c) - unknown.Start - 8) < 1e-6);
        Clip tiny = NewClip(first, 1);
        (tiny.Start, tiny.Bpm) = (400, 125);
        mix.Clips.Add(tiny);
        unknown.Bpm = 125;
        string kept = mix.ToJson();
        Check("too short a tune is left alone, and so is the rest", Blend.Between(mix, unknown, tiny, options) is null && kept == mix.ToJson());
    }

    /// <summary>Tunes of 94 and twice 120 BPM: none sets the tempo of the others.</summary>
    private static void Tempos(Clip first)
    {
        Clip Tune(double bpm, double start)
        {
            Clip clip = first.Copy();
            (clip.Id, clip.Title, clip.Bpm, clip.FirstBeat, clip.Start, clip.Length, clip.In, clip.Out) = (Guid.NewGuid().ToString("N"), $"{bpm}", bpm, 0, start, 120, 0, 120);
            (clip.Speed, clip.Tempo, clip.Volume, clip.Bass, clip.FadeIn, clip.FadeOut, clip.Cues) = (1, new Curve(), new Curve(), new Band(), null, null, []);
            return clip;
        }
        Clip a = Tune(94, 0), b = Tune(120, 110), c = Tune(121, 220);
        var mix = new Mix { Clips = [a, b, c] };
        double Heard(Clip clip, double at) => new TimeMap(clip.Speed, clip.Tempo).TempoAt(at) * clip.Bpm!.Value;
        // Where both sound, beat n of the blend must come at the same time in both.
        double Apart(Clip old, Clip next)
        {
            TimeMap x = new(old.Speed, old.Tempo), y = new(next.Speed, next.Tempo);
            double beats = (old.FadeOut!.To - old.FadeOut.From) * old.Bpm!.Value / 60, most = 0;
            for (double n = 0; n <= beats + 1e-6; n++)
                most = Math.Max(most, Math.Abs(old.Start + x.ToHeard(old.FadeOut.From + n * 60 / old.Bpm.Value) - x.ToHeard(old.In)
                    - (next.Start + y.ToHeard(next.FadeIn!.From + n * 60 / next.Bpm!.Value) - y.ToHeard(next.In))));
            return most;
        }
        // As an earlier version left them, everything at the tempo of the first.
        (b.Speed, c.Speed) = (94 / 120.0, 94 / 121.0);
        var options = new BlendOptions();
        Check("three tunes blended", Blend.All(mix, options) == 2);
        Check($"each at its own tempo ({Heard(a, 40):F1}, {Heard(b, 60):F1}, {Heard(c, 60):F1})", Heard(a, 40) == 94 && Math.Abs(Heard(b, 60) - 120) < 1e-9 && Math.Abs(Heard(c, 60) - 121) < 1e-9);
        Check($"in step while it glides from {Heard(a, a.FadeOut!.Tempo!.From):F1} to {Heard(b, b.FadeIn!.Tempo!.To):F1}, within {Apart(a, b) * 1e6:F1} µs", Apart(a, b) < 1e-6 && Apart(b, c) < 1e-6);
        double bars = (a.FadeOut.To - a.FadeOut.Tempo.From) * 94 / 240 + (b.FadeIn.Tempo.To - b.FadeIn.To) * 120 / 240;
        Check($"a large change takes longer than the blend ({bars:F0} bars for 8)", bars is > 12 and < 17);
        // What is heard; a level curve may have a point more or less.
        string AllHeard() => string.Join(";", mix.Clips.Select(t => string.Join(",", new[] { t.Start, t.In, t.Out, t.Speed }
            .Concat(Enumerable.Range(0, 60).SelectMany(n => new[] { t.Tempo.At(n * 2), t.Volume.At(n * 2), t.Bass.At(n * 2) })).Select(v => $"{v:F6}"))));
        string once = AllHeard();
        Blend.All(mix, options);
        Check("the same a second time", AllHeard() == once);

        Blend.All(mix, options with { Tempo = MixTempo.Median });
        Check($"all at the median ({Heard(a, 40):F1}, {Heard(b, 60):F1}, {Heard(c, 60):F1})", new[] { a, b, c }.All(t => Math.Abs(Heard(t, 60) - 120) < 1e-9 && Math.Abs(Heard(t, t.Out) - 120) < 1e-6) && Apart(a, b) < 1e-6);
        Check("the median takes half time for the same", Math.Abs(Blend.MedianTempo([Tune(62, 0), Tune(125, 0), Tune(124, 0)])!.Value - 124) < 1e-9);
        Blend.ResetTempo(mix, [a], options);
        Check("one tune back at its original tempo, still in step", Heard(a, 40) == 94 && Math.Abs(Heard(b, 60) - 120) < 1e-9 && Apart(a, b) < 1e-6 && Apart(b, c) < 1e-6);
        Blend.ResetTempo(mix, mix.Clips, options);
        Check("all of them", AllHeard() == once);

        Blend.SetDrift(b, 1.1);
        Blend.Again(mix, b, options);
        double early = Heard(b, b.FadeIn!.Tempo!.To), late = Heard(b, b.FadeOut!.Tempo?.From ?? b.FadeOut.From);
        Check($"a tune that gets steadily faster ({early:F1} to {late:F1} BPM), in step at both ends", early > 121 && late is > 128 and < 132 && Math.Abs(Blend.Drift(b) - 1.1) < 1e-9 && Apart(a, b) < 1e-6 && Apart(b, c) < 1e-6);
        Snapshot(mix);
        Blend.SetDrift(b, 1);
        Blend.Again(mix, b, options);
        Check("and steady again", AllHeard() == once);
        (b.Speed, b.SpeedByHand) = (1.05, true);
        Blend.All(mix, options);
        Check("a speed chosen by hand stays", b.Speed == 1.05 && Apart(a, b) < 1e-6 && Apart(b, c) < 1e-6);
        // From a setlist to a mix.
        List<Clip> list = [Tune(94, 0), Tune(125, 0), Tune(96, 0), Tune(124, 0), Tune(98, 0)];
        foreach (Clip tune in list) tune.Key = "Am";
        List<Clip> ordered = AutoMix.InBestOrder(list);
        Check($"a setlist in its best order: {string.Join(", ", ordered.Select(t => t.Title))}", ordered[0] == list[0] && ordered.Zip(ordered.Skip(1), (x, y) => Math.Abs(x.Bpm!.Value - y.Bpm!.Value)).Count(d => d > 5) == 1);
        (List<Clip> made, int blended) = AutoMix.Build(ordered, [.. ordered.Select(_ => 100.0)], 60, options);
        double length = made.Max(MixPlan.EndOf);
        Check($"a mix of 5 tunes, a minute of each: {length:F0} s, {blended} blends", blended == 4 && length is > 180 and < 300 && made.All(t => t.Out <= 60.001) && made[^1].Volume.At(made[^1].Out) == 0
            && made.Zip(made.Skip(1)).All(p => p.First.Lane != p.Second.Lane && p.Second.Start < MixPlan.EndOf(p.First) && Apart(p.First, p.Second) < 1e-6) && list.All(t => t.Start == 0 && t.FadeIn is null));
        Check("without a beat they follow one another, faded", AutoMix.Build([.. list.Take(2).Select(t => { Clip u = t.Copy(); u.Bpm = null; return u; })], [100, 100], null, options) is { Blended: 1 } plain && plain.Clips[0].Out == 100);
        Check("the tempo survives saving", Mix.FromJson(mix.ToJson()).ToJson() == mix.ToJson());

        Clip[] setlist = [Tune(94, 0), Tune(120, 0), Tune(120, 0)];
        (List<Clip> full, int transitions) = AutoMix.Build(setlist, [120, 120, 103], null, options);
        Check("94 / 120 / 120 BPM keep their own tempos with beats aligned on both transitions",
            transitions == 2 && full.Zip(setlist).All(pair => Math.Abs(Heard(pair.First, 60) - pair.Second.Bpm!.Value) < 1e-6)
            && Apart(full[0], full[1]) < 1e-6 && Apart(full[1], full[2]) < 1e-6);
        Check("a natural ending between phrases plays to the end", full[^1].Out == 103 && full[^1].Volume.At(103) == 1);
        var median = AutoMix.Build(setlist, [120, 120, 103], null, options with { Tempo = MixTempo.Median });
        Check("median gives all three tunes 120 BPM", median.Clips.All(clip => Math.Abs(Heard(clip, 60) - 120) < 1e-6));
        setlist[1].FirstBeat = setlist[2].FirstBeat = 0.015;
        var limited = AutoMix.Build(setlist[1..], [120, 120], 64, options);
        Check("a phrase just past the limit never extends a tune", limited.Blended == 1 && limited.Clips.All(t => t.Out is > 60 and <= 64)
            && limited.Clips[1].Volume.At(limited.Clips[1].Out) == 0 && Apart(limited.Clips[0], limited.Clips[1]) < 1e-6);

        // Expected from scoring whole permutations, including half-time and different keys.
        (int Bpm, string Key)[] entries = [(156, "Am"), (180, "Dm"), (160, "F#m"), (73, "C"), (72, "G"),
            (102, "F#m"), (152, "C"), (109, "A"), (170, "Cm"), (173, "Cm")];
        List<Clip> mixed = [.. entries.Select(entry => new Clip { Bpm = entry.Bpm, Key = entry.Key })];
        Check("the same best order when only changed transitions are scored",
            AutoMix.InBestOrder(mixed).Select(clip => mixed.IndexOf(clip)).SequenceEqual([0, 6, 3, 4, 2, 8, 9, 1, 5, 7]));
        Clip unknown = new();
        Check("ties and repeated tunes keep their order", AutoMix.InBestOrder([unknown, mixed[0], mixed[0], unknown])
            .SequenceEqual([unknown, mixed[0], mixed[0], unknown]));
        foreach (double bpm in new[] { -120, 0, 1e9 })
        {
            bool refused = false;
            try { Mix.FromJson(new Mix { Setlist = [Tune(bpm, 0)] }.ToJson()); }
            catch (InvalidDataException) { refused = true; }
            Check($"invalid beat grid ({bpm} BPM) refused on load", refused);
        }

        // A mix of version 1, which went back to its own tempo behind the blend.
        var old = new Mix { Version = 1, Clips = [Tune(94, 0), Tune(120, 100)] };
        (old.Clips[1].Speed, old.Clips[1].FadeIn, old.Clips[0].FadeOut) = (94 / 120.0, new BlendMark(0, 16), new BlendMark(99, 119, 120));
        old.Clips[1].Tempo.Points = [new CurvePoint(16, 1), new CurvePoint(32, 120 / 94.0)];
        old = Mix.FromJson(old.ToJson());
        Blend.All(old, options);
        Check("a mix of an earlier version loses its old tempo too", Math.Abs(Heard(old.Clips[1], 60) - 120) < 1e-9);
    }

    private static void Snapshot(Mix mix)
    {
        string before = mix.ToJson();
        var snapshot = new Mix { Clips = [.. mix.Clips.Select(t => t.Copy())] };
        Check("clip snapshots include all settings", snapshot.ToJson() == before);
        foreach (Clip clip in snapshot.Clips)
        {
            foreach (Curve curve in clip.Curves)
                curve.Add(42, 0.5);
            clip.Bass.Gain = clip.Mid.Gain = clip.Treble.Gain = 0;
            clip.Cues.Add(1);
            clip.Tracks[0].Mute = true;
            clip.Tracks[0].Volume.Add(1, 0);
            clip.Tracks.RemoveAt(0);
            clip.FadeIn?.Tempo?.Was.Clear();
            clip.FadeOut?.Tempo?.Was.Clear();
        }
        Check("edits to a snapshot leave tracks, curves and saved glides independent", mix.ToJson() == before);
    }

    private static string Rounded(Mix mix) => System.Text.RegularExpressions.Regex.Replace(mix.ToJson(), @"-?\d+\.\d+(E-?\d+)?",
        m => Math.Round(double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture), 6).ToString("F5", System.Globalization.CultureInfo.InvariantCulture));

    private static async Task Loops(StemService stems, string file)
    {
        double beat = 24 * 63 * 312 / 985248.6;
        Clip clip = NewClip(file, 6);
        // From the middle of one note to the middle of another, four times.
        clip.Loop = new TuneLoop(beat * 2.5, beat * 4.5, 4);
        clip.Out = clip.ArrangedLength;
        var mix = new Mix { Clips = [clip] };
        await stems.Finish(mix.Clips, null, default);
        double[] plain = Attacks(Render(MixPlan.Create(mix, stems), clip.Out));
        clip.Speed = 1.2;
        await stems.Finish(mix.Clips, null, default);
        double[] faster = Attacks(Render(MixPlan.Create(mix, stems), clip.Out / 1.2));
        // The first note is left out: from the chips' power-on state the envelope sets in late.
        (plain, faster) = (plain[1..], faster[1..]);
        double[] gaps = [.. plain.Zip(plain.Skip(1), (a, b) => b - a)], fasterGaps = [.. faster.Zip(faster.Skip(1), (a, b) => b - a)];
        Check($"{plain.Length} notes with the loop, all {beat:F3} s apart (off by {gaps.Max(g => Math.Abs(g - beat)) * 1000:F1} ms)",
            plain.Length >= 17 && gaps.All(g => Math.Abs(g - beat) < 0.006));
        Check($"{faster.Length} notes 20 % faster, all {beat / 1.2:F3} s apart (off by {fasterGaps.Max(g => Math.Abs(g - beat / 1.2)) * 1000:F1} ms)",
            faster.Length == plain.Length && fasterGaps.All(g => Math.Abs(g - beat / 1.2) < 0.006));
    }

    /// <summary>What the way from the voices to the file adds of its own.</summary>
    private static void Quality()
    {
        static double Db(double ratio) => 20 * Math.Log10(ratio);
        static double Rms(IEnumerable<double> values) => Math.Sqrt(values.Average(v => v * v));
        foreach (double hertz in new[] { 1000.0, 10000, 18000 })
        {
            double turn = 2 * Math.PI * hertz / Rate, step = 1.0002;
            short[] sine = [.. Enumerable.Range(0, Rate).Select(i => (short)Math.Round(20000 * Math.Sin(i * turn)))];
            var read = new float[20000];
            Interpolator.Read(sine, 1000.3, step, read);
            double off = Db(Rms(read.Select((v, i) => v * 32768 - 20000 * Math.Sin((1000.3 + i * step) * turn))) / (20000 / Math.Sqrt(2)));
            Check($"reading {hertz / 1000:F0} kHz between the samples is {off:F0} dB off", off < (hertz < 15000 ? -75 : -60));
        }
        double high = 2 * Math.PI * 19000 / Rate;
        short[] top = [.. Enumerable.Range(0, Rate).Select(i => (short)Math.Round(20000 * Math.Sin(i * high)))];
        var fast = new float[20000];
        Interpolator.Read(top, 1000, 1.4, fast);
        double left = Db(Rms(fast.Select(v => (double)v)) * 32768 / (20000 / Math.Sqrt(2)));
        Check($"40 % faster, what no longer fits is gone ({left:F0} dB)", left < -50);

        var limiter = new Limiter();
        const int Frames = Rate;
        double tone = 2 * Math.PI * 441 / Rate;
        var given = new float[Frames];
        var taken = new float[Frames];
        // Quiet, then almost twice too loud, then quiet again.
        for (int i = 0; i < Frames; i++)
        {
            given[i] = (float)((i is > 8820 and < 30870 ? 1.8 : 0.9) * Math.Sin(i * tone));
            taken[i] = limiter.Next(given[i], given[i]).Left;
        }
        Check($"the limiter keeps the peak at {taken.Max(Math.Abs):F3}", taken.Max(Math.Abs) <= Limiter.Ceiling + 1e-4);
        Check("and leaves alone what is not too loud", Enumerable.Range(Limiter.Delay, 8000).All(i => taken[i] == given[i - Limiter.Delay]));
        double Part(int number)
        {
            double re = 0, im = 0;
            for (int i = 0; i < 4400; i++)   // 44 whole waves
            {
                (double sin, double cos) = Math.SinCos((20000 + i) * tone * number);
                (re, im) = (re + taken[20000 + i] * cos, im + taken[20000 + i] * sin);
            }
            return Math.Sqrt(re * re + im * im);
        }
        double bent = Db(Enumerable.Range(2, 8).Sum(Part) / Part(1));
        Check($"twice too loud, it bends the waves by {bent:F0} dB", bent < -50);
    }

    private static async Task Export(StemService stems, string file, string path)
    {
        Clip a = NewClip(file, 4), b = NewClip(file, 4);
        (b.Start, b.Lane, b.Speed) = (2, 1, 1.25);
        await MixExport.ToFile(new Mix { Clips = [a, b] }, stems, path, null, default);
        int frames = FileChecks.ReadWav(path).Length / 2;
        Check($"WAV of {frames / (double)Rate:F2} s", Math.Abs(frames - 5.2 * Rate) < 2);

        string flac = Path.ChangeExtension(path, "flac"), mp3 = Path.ChangeExtension(path, "mp3");
        await MixExport.ToFile(new Mix { Clips = [a, b] }, stems, flac, null, default);
        await MixExport.ToFile(new Mix { Clips = [a, b] }, stems, mp3, null, default);
        FileChecks.Exports(Check, path, flac, mp3);

        string json = new Mix { Clips = [a, b] }.ToJson();
        Check("a mix survives saving and loading", Mix.FromJson(json).ToJson() == json);
        InCollection(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "collections"), file);
    }

    /// <summary>A mix finds the tunes of the HVSC wherever that lies, by small collections of one tune.</summary>
    private static void InCollection(string folder, string tune)
    {
        byte[] data = File.ReadAllBytes(tune), other = [.. data];
        other[0x20] ^= 1;
        string md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(data)).ToLowerInvariant();
        string Collection(string name, string within, byte[] content, string listed)
        {
            string root = Path.Combine(folder, name, "C64Music");
            Directory.CreateDirectory(Path.Combine(root, "DOCUMENTS"));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, within))!);
            File.WriteAllBytes(Path.Combine(root, within), content);
            File.WriteAllText(Path.Combine(root, "DOCUMENTS", "Songlengths.md5"), $"[Database]\n; /{listed}\n{md5}=1:00\n");
            return root;
        }
        const string Here = "MUSICIANS/T/Test/Tune.sid", There = "MUSICIANS/N/New/Tune.sid";
        string one = Collection("one", Here, data, Here), two = Collection("two", Here, data, Here), moved = Collection("moved", There, data, There);
        // The old name now belongs to another tune.
        string replaced = Collection("replaced", There, data, There);
        Directory.CreateDirectory(Path.Combine(replaced, "MUSICIANS/T/Test"));
        File.WriteAllBytes(Path.Combine(replaced, Here), other);

        string saved = Path.Combine(folder, "mix.sidmix"), full = Path.GetFullPath(Path.Combine(one, Here));
        MixFile.Save(saved, new Mix { Clips = [NewClip(full, 60)] }, one);
        string text = File.ReadAllText(saved);
        Check("a mix holds no folder of this computer", text.Contains($"\"hvsc:/{Here}\"") && !text.Contains("collections") && text.Contains(md5));
        string? Opened(string? hvsc) => MixFile.Load(saved, hvsc).Clips[0].File;
        Check("it opens with the collection elsewhere", Opened(two) == Path.GetFullPath(Path.Combine(two, Here)) && Opened(one) == full);
        Check("and finds a tune that was moved", Opened(moved) == Path.GetFullPath(Path.Combine(moved, There)) && Opened(replaced) == Path.GetFullPath(Path.Combine(replaced, There)));
        Mix lost = MixFile.Load(saved, null);
        Check("without a collection it opens too, and finds the tune later", lost.Clips[0].File == "hvsc:/" + Here && MixFile.Locate(lost.Clips[0], two) && lost.Clips[0].File == Path.GetFullPath(Path.Combine(two, Here)));
        MixFile.Save(saved, MixFile.Load(saved, null), null);
        Check("saved without one, it keeps what it knows", File.ReadAllText(saved) == text);
        MixFile.Save(saved, new Mix { Clips = [NewClip(full, 60)] }, two);
        Check("a tune of another copy of the collection counts as well", File.ReadAllText(saved) == text || File.ReadAllText(saved).Contains($"\"hvsc:/{Here}\""));

        // As versions up to 0.3.1 saved them, on another computer.
        File.WriteAllText(saved, new Mix { Clips = [NewClip(@"D:\Music\C64Music\MUSICIANS\T\Test\Tune.sid", 60)] }.ToJson());
        Check("an old mix with the full path of another computer opens", Opened(two) == Path.GetFullPath(Path.Combine(two, Here)));
        File.WriteAllText(saved, new Mix { Clips = [NewClip(full, 60)] }.ToJson());
        Check("and one of this computer as before", Opened(two) == full);
        File.WriteAllText(saved, new Mix { Clips = [NewClip("hvsc:/MUSICIANS/../../../one/C64Music/MUSICIANS/T/Test/Tune.sid", 60)] }.ToJson());
        Check("no path leads out of the collection", Opened(two)!.StartsWith("hvsc:"));
        string own = Path.Combine(folder, "own.sid");
        File.WriteAllBytes(own, data);
        MixFile.Save(saved, new Mix { Clips = [NewClip(own, 60)] }, one);
        Check("tunes outside keep their full path", Opened(null) == own && File.ReadAllText(saved).Contains(System.Text.Json.JsonSerializer.Serialize(own)));

        // A project with its tunes: one of the collection, two of the same name from elsewhere.
        string twin = Path.Combine(folder, "twin", "own.sid"), package = Path.Combine(folder, "My project.7z");
        Directory.CreateDirectory(Path.GetDirectoryName(twin)!);
        File.WriteAllBytes(twin, other);
        Mix three = new() { Clips = [NewClip(full, 60), NewClip(own, 60), NewClip(twin, 60), NewClip(full, 30)] };
        three.Clips[1].Volume.Add(5, 0.5);
        ProjectPackage.Export(package, three, one);
        string unpacked = ProjectPackage.Import(package), home = Path.GetDirectoryName(unpacked)!;
        string[] within = [.. Directory.GetFiles(home, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(home, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];
        Check($"a project holds {string.Join(", ", within)}", within.SequenceEqual(["My project.sidmix", "playlist.txt", $"tunes/{Here}", "tunes/own/own 2.sid", "tunes/own/own.sid"]));
        Check("and no folder of this computer", !File.ReadAllText(unpacked).Contains("collections") && !File.ReadAllText(Path.Combine(home, "playlist.txt")).Contains("collections"));
        Mix back = MixFile.Load(unpacked, null);
        Check("without a collection its own tunes are used, byte for byte", back.Clips.Count == 4 && back.Clips.Zip(three.Clips).All(c => File.ReadAllBytes(c.First.File).AsSpan().SequenceEqual(File.ReadAllBytes(c.Second.File)))
            && back.Clips.All(c => c.File.StartsWith(home)) && back.Clips[1].Volume.At(5) == 0.5);
        Check("with one those of the collection", MixFile.Load(unpacked, two).Clips[0].File == Path.GetFullPath(Path.Combine(two, Here)));
        MixFile.Save(unpacked, back, null);
        string elsewhere = Path.Combine(folder, "carried");
        Directory.Move(home, elsewhere);
        Check("saved and carried elsewhere it still finds them", MixFile.Load(Path.Combine(elsewhere, "My project.sidmix"), null).Clips.All(c => c.File.StartsWith(elsewhere) && File.Exists(c.File)));
        string first = ProjectPackage.Import(package), again = ProjectPackage.Import(package);
        Check("unpacked twice, the first stays as it is", first != again && File.Exists(first) && File.Exists(again));

        string bad = Path.Combine(folder, "bad.7z");
        using (FileStream file = File.Create(bad))
        using (var writer = new SharpCompress.Writers.SevenZip.SevenZipWriter(file, new SharpCompress.Writers.SevenZip.SevenZipWriterOptions(SharpCompress.Common.CompressionType.LZMA2)))
        {
            foreach (string name in new[] { "bad.sidmix", "tunes/../../escaped.sid", "tunes/run.exe", "start.bat", "tunes/own/good.sid" })
                writer.Write(name, new MemoryStream(name.EndsWith("mix") ? System.Text.Encoding.UTF8.GetBytes(new Mix().ToJson()) : data), null);
        }
        string kept = Path.GetDirectoryName(ProjectPackage.Import(bad))!;
        Check("of a foreign package only mix and tunes are unpacked", Directory.GetFiles(kept, "*", SearchOption.AllDirectories).Length == 2 && !File.Exists(Path.Combine(folder, "escaped.sid")) && !File.Exists(Path.Combine(kept, "escaped.sid")));
        byte[] broken = File.ReadAllBytes(package);
        for (int i = 40; i < broken.Length; i += 7) broken[i] ^= 0x55;
        File.WriteAllBytes(bad, broken);
        string refused = "";
        try { ProjectPackage.Import(bad); }
        catch (InvalidDataException e) { refused = e.Message; }
        Check($"a damaged one is refused ({refused})", refused.Length > 0);
    }

    // ---- helpers ----------------------------------------------------------------

    public static void Sample(string folder)
    {
        Directory.CreateDirectory(folder);
        string tone = Path.Combine(folder, "tone.sid");
        File.WriteAllBytes(tone, Tune(beat: false));
        Clip clip = NewClip(tone, 4);
        (clip.Start, clip.Speed) = (1, 1.25);
        clip.Tracks[0].Gain = 0.5;
        File.WriteAllText(Path.Combine(folder, "sample.sidmix"), new Mix { Clips = [clip] }.ToJson());
    }

    /// <summary>Whether what a package exported from the sample is right.</summary>
    public static int Package(string sample, string wav)
    {
        int[] file = FileChecks.ReadWav(wav);
        float[] left = [.. Enumerable.Range(0, file.Length / 2).Select(i => file[i * 2] / (float)(1 << 23))];
        Check($"{sample}: {left.Length / (double)Rate:F2} s, expected 4.20", Math.Abs(left.Length / (double)Rate - 4.2) < 0.01);
        FileChecks.Exports(Check, wav, Path.ChangeExtension(wav, "flac"), Path.ChangeExtension(wav, "mp3"));
        Pitch("the package's own export, 25 % faster", left, 2, 4, ToneHz);
        return _failures == 0 ? 0 : 1;
    }

    private static Clip NewClip(string file, double length) => new()
    {
        File = file, Song = 1, Length = length, Out = length, Tracks = [new Track(), new Track(), new Track(), new Track()]
    };

    /// <summary>The left channel.</summary>
    private static float[] Render(MixPlan plan, double seconds)
    {
        var renderer = new MixRenderer(Rate);
        var left = new float[(int)(seconds * Rate)];
        var block = new float[1024];
        for (int at = 0; at < left.Length; at += 512)
        {
            renderer.Render(plan, at, block);
            for (int i = 0; i < 512 && at + i < left.Length; i++)
                left[at + i] = block[i * 2];
        }
        return left;
    }

    private static double Level(float[] sound, double from, double to) =>
        Math.Sqrt(sound[(int)(from * Rate)..(int)(to * Rate)].Average(s => (double)s * s));

    private static void Pitch(string what, float[] sound, double from, double to, double expected)
    {
        double first = 0, last = 0, dip = -Level(sound, from, to) / 2;
        int count = -1;
        bool dipped = false;
        for (int i = (int)(from * Rate) + 1; i < (int)(to * Rate); i++)
        {
            dipped |= sound[i] < dip;
            if (!dipped || sound[i - 1] >= 0 || sound[i] < 0) continue;
            dipped = false;
            last = i - 1 + sound[i - 1] / (double)(sound[i - 1] - sound[i]);
            if (++count == 0) first = last;
        }
        double pitch = count * Rate / (last - first);
        Check($"{what}: {pitch:F2} Hz, expected {expected:F2}", Math.Abs(pitch / expected - 1) < 0.003);
    }

    /// <summary>Where the level jumps up after a quiet moment.</summary>
    private static double[] Attacks(float[] sound)
    {
        const int Window = 88;
        var levels = Enumerable.Range(0, sound.Length / Window).Select(w => sound.AsSpan(w * Window, Window).ToArray().Max(Math.Abs)).ToArray();
        float loud = levels.Max() * 0.5f;
        List<double> attacks = [];
        for (int i = 1; i < levels.Length; i++)
            if (levels[i] >= loud && levels[i - 1] < loud && (attacks.Count == 0 || i * Window / (double)Rate - attacks[^1] > 0.1))
                attacks.Add(i * Window / (double)Rate);
        return [.. attacks];
    }

    /// <summary>A PSID with one voice at 440 Hz: held, or struck every so many frames and dying away.</summary>
    internal static byte[] Tune(bool beat, byte frames = 24)
    {
        byte ad = (byte)(beat ? 0x08 : 0x00), sr = (byte)(beat ? 0x00 : 0xf0);
        byte[] init =
        [
            0xa9, 0x0f, 0x8d, 0x18, 0xd4, 0xa9, ad, 0x8d, 0x05, 0xd4, 0xa9, sr, 0x8d, 0x06, 0xd4,
            0xa9, 0x45, 0x8d, 0x00, 0xd4, 0xa9, 0x1d, 0x8d, 0x01, 0xd4, 0xa9, (byte)(beat ? 0x10 : 0x11), 0x8d, 0x04, 0xd4,
            0xa9, 0x01, 0x8d, 0x00, 0x11, 0x60
        ];
        // DEC $1100; BNE end; LDA #24; STA $1100; LDA #$10; STA $D404; LDA #$11; STA $D404; end: RTS
        byte[] play = beat
            ? [0xce, 0x00, 0x11, 0xd0, 0x0f, 0xa9, frames, 0x8d, 0x00, 0x11, 0xa9, 0x10, 0x8d, 0x04, 0xd4, 0xa9, 0x11, 0x8d, 0x04, 0xd4, 0x60]
            : [0x60];
        var header = new byte[0x7c];
        "PSID"u8.CopyTo(header);
        int at = 4;
        foreach (int word in new[] { 2, 0x7c, 0x1000, 0x1000, 0x1000 + init.Length, 1, 1 })
        {
            header[at++] = (byte)(word >> 8);
            header[at++] = (byte)word;
        }
        header[0x77] = 0x24;   // PAL, 8580
        return [.. header, .. init, .. play];
    }

    private static void Check(string what, bool ok)
    {
        if (!ok) _failures++;
        Console.WriteLine($"{(ok ? "ok   " : "FAIL ")} {what}");
    }
}
