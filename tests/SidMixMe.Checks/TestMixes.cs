using System.Text;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

/// <summary>
/// Builds mixes of real tunes to listen to, each with a list of its transitions and what
/// could be measured in them. They hold other people's music and stay on this computer.
/// </summary>
internal static class TestMixes
{
    private const int Rate = Player.SampleRate, Hop = 220;

    private sealed record Spec(string Name, string About, string[] Tunes, double Seconds, BlendOptions Options, Action<Mix>? Before = null, bool Blended = true);

    private const string Commando = "H/Hubbard_Rob/Commando", Cybernoid = "T/Tel_Jeroen/Cybernoid", Bakery = "G/Galway_Martin/Comic_Bakery",
        Monty = "H/Hubbard_Rob/Monty_on_the_Run", Sleepwalk = "C/Cadaver/Sleepwalk_2SID", Lovefunk = "C/Connolly_Sean/Lovefunk_2SID", Athena = "G/Galway_Martin/Athena";

    private static readonly Spec[] All =
    [
        new("03-vier-tunes-8-takte", "Vier Tunes, je 75 s, Übergänge über 8 Takte mit Basswechsel (die Voreinstellung).", [Commando, Cybernoid, Bakery, Athena], 75, new()),
        new("04a-vergleich-4-takte", "Dasselbe Paar wie 04b bis 04d, Übergang über 4 Takte.", [Commando, Bakery], 60, new(4)),
        new("04b-vergleich-16-takte", "Dasselbe Paar, Übergang über 16 Takte.", [Commando, Bakery], 90, new(16)),
        new("04c-vergleich-ohne-basswechsel", "Dasselbe Paar, 8 Takte, beide Bässe laufen durch.", [Commando, Bakery], 60, new(8, SwapBass: false)),
        new("04d-vergleich-tonart-angepasst", "Dasselbe Paar, 8 Takte, zweites Tune mit \"Match key\" in der Tonhöhe angepasst.", [Commando, Bakery], 60, new(),
            Before: mix => mix.Clips[1].Semitones = MusicKey.PitchToFit(mix.Clips[1], mix.Clips[0]) ?? 0),
        new("05-zwei-sid-chips", "Zwei Tunes für zwei SID-Chips, in Stereo.", [Sleepwalk, Lovefunk], 75, new()),
        new("06-eigenes-tempo-danach", "Monty kommt im Tempo von Commando herein (33 % schneller) und kehrt danach in 8 Takten zu seinem eigenen zurück.", [Commando, Monty], 75, new(OwnTempoAfter: true)),
        new("07-stimme-in-schleife", "Die dritte Stimme von Commando läuft ab 0:30 als Schleife über 4 Takte weiter, auch in den Übergang hinein.", [Commando, Bakery], 60, new(),
            Before: mix =>
            {
                Clip clip = mix.Clips[0];
                double beat = 60 / clip.Bpm!.Value, from = clip.FirstBeat + Math.Round(30 / beat / 4) * 4 * beat;
                clip.Tracks[2].Loop = new VoiceLoop(from, from + 16 * beat, clip.Out);
            }),
        new("08-klang-im-vergleich", "Sechsmal dieselben 20 s von Cybernoid: üblich (6581, libresidfp), dunkler Filter, heller Filter, 2200 pF, 8580, SIDLite. Hart geschnitten.",
            [Cybernoid, Cybernoid, Cybernoid, Cybernoid, Cybernoid, Cybernoid], 20, new(), Blended: false, Before: mix =>
            {
                ChipSound old = ChipSound.Default with { Chip = ChipChoice.Mos6581 };
                ChipSound[] sounds = [old, old with { Curve6581 = 0.1, Range6581 = 0.3 }, old with { Curve6581 = 0.9, Range6581 = 0.7 }, old with { Capacitors6581 = FilterCapacitors.Pf2200 },
                    ChipSound.Default with { Chip = ChipChoice.Mos8580 }, old with { Engine = SoundEngine.SidLite }];
                string[] names = ["üblich", "dunkler Filter", "heller Filter", "2200 pF", "8580", "SIDLite"];
                for (int i = 0; i < sounds.Length; i++)
                    (mix.Clips[i].Sound, mix.Clips[i].Title) = (sounds[i], $"{mix.Clips[i].Title}, {names[i]}");
            })
    ];

    /// <summary>The mixes that go along with the program: only what is done with the tunes, not the tunes.</summary>
    public static async Task<int> Examples(string folder, string hvsc)
    {
        (string From, string Name, string[]? Titles)[] wanted =
        [
            ("03", "1 Four tunes, blended over 8 bars", null), ("06", "2 Back to its own tempo", null), ("07", "3 One voice in a loop", null), ("05", "4 Two SID chips in stereo", null),
            ("08", "5 One tune, six chip sounds", ["usual", "dark filter", "bright filter", "2200 pF", "8580", "SIDLite"])
        ];
        Directory.CreateDirectory(folder);
        using var stems = new StemService(C64Roms.None, Rate);
        foreach ((string from, string name, string[]? titles) in wanted)
        {
            Mix mix = await Build(All.First(s => s.Name.StartsWith(from)), hvsc, stems);
            if (titles is not null)
                for (int i = 0; i < titles.Length; i++)
                    mix.Clips[i].Title = $"{mix.Clips[i].Title.Split(',')[0]}, {titles[i]}";
            MixFile.Save(Path.Combine(folder, name + ".sidmix"), mix, hvsc);
            Console.WriteLine($"{name}: {string.Join(", ", mix.Clips.Select(c => c.Title))}");
        }
        return 0;
    }

    public static async Task<int> Run(string folder, string hvsc, string? only)
    {
        Directory.CreateDirectory(folder);
        using var stems = new StemService(C64Roms.None, Rate);
        foreach (Spec spec in All.Where(s => only is null || s.Name.StartsWith(only)))
        {
            Mix mix = await Build(spec, hvsc, stems);
            string path = Path.Combine(folder, spec.Name);
            MixFile.Save(path + ".sidmix", mix, hvsc);
            await MixExport.ToFile(mix, stems, path + ".flac", null, default);
            await MixExport.ToFile(mix, stems, path + ".mp3", null, default);
            string sheet = await Sheet(spec, mix, stems);
            File.WriteAllText(path + ".txt", sheet, new UTF8Encoding(true));
            Console.WriteLine(sheet);
        }
        return 0;
    }

    private static async Task<Mix> Build(Spec spec, string hvsc, StemService stems)
    {
        var mix = new Mix();
        foreach (string tune in spec.Tunes)
        {
            string file = Path.GetFullPath(Path.Combine(hvsc, "MUSICIANS", tune + ".sid"));
            byte[] data = StemService.ReadSid(file);
            SidFile info = SidFile.Parse(data);
            double length = SongLengths.Lookup(Path.Combine(hvsc, "DOCUMENTS", "Songlengths.md5"), data, info.StartSong) ?? 180;
            SidRecording recording = await stems.Record(file, info.StartSong, Math.Min(length, 90));
            TuneAnalysis found = TuneAnalysis.Of(recording).AsHeard(recording);
            mix.Clips.Add(new Clip
            {
                File = file, Song = info.StartSong, Title = info.Title, Author = info.Author, Length = length, Out = Math.Min(length, spec.Seconds),
                Start = mix.Clips.Count * spec.Seconds, Bpm = found.Bpm, FirstBeat = found.FirstBeat, Key = found.Key, Tuning = found.Tuning,
                Tracks = [.. Enumerable.Range(0, info.Chips * Clip.TracksPerChip).Select(_ => new Track())]
            });
        }
        spec.Before?.Invoke(mix);
        if (spec.Blended)
            Blend.All(mix, spec.Options);
        return mix;
    }

    private static async Task<string> Sheet(Spec spec, Mix mix, StemService stems)
    {
        var text = new StringBuilder();
        text.AppendLine(spec.Name).AppendLine(spec.About).AppendLine();
        float[] whole = Render(MixPlan.Create(mix, stems));
        for (int i = 0; i < mix.Clips.Count; i++)
        {
            Clip clip = mix.Clips[i];
            text.AppendLine($"{Clock(clip.Start)}  {clip.Title} ({clip.Author}), {clip.Bpm:F1} BPM, {clip.Key}{(clip.Semitones == 0 ? "" : $", {clip.Semitones:+0.00;-0.00} Halbtöne")}");
            if (i == 0 || clip.FadeIn is not { } fade)
                continue;
            Clip old = mix.Clips[i - 1];
            var time = new TimeMap(clip.Speed, clip.Tempo);
            double from = clip.Start + time.ToHeard(fade.From) - time.ToHeard(clip.In), to = clip.Start + time.ToHeard(fade.To) - time.ToHeard(clip.In);
            text.AppendLine($"       Übergang {Clock(from)} bis {Clock(to)}, Tempo {(clip.Speed - 1) * 100:+0.0;-0.0;0} %, {MusicKey.OfClip(old)} zu {MusicKey.OfClip(clip)}: {(MusicKey.Fits(MusicKey.OfClip(old), MusicKey.OfClip(clip)) ? "passt" : "passt nicht")}");
            float[] a = await Alone(old, stems), b = await Alone(clip, stems);
            (double lag, double match, double atZero) = Lag(a, b, from, to, 60 / (old.Bpm ?? 120));
            text.AppendLine($"       Beats: beste Deckung bei {lag * 1000:+0;-0;0} ms ({match:F2}, ohne Verschieben {atZero:F2})");
            double length = to - from;
            text.AppendLine($"       Pegel: vorher {Level(whole, from - 8, from):F1} dB, erste Hälfte {Level(whole, from, from + length / 2):F1}, zweite {Level(whole, from + length / 2, to):F1}, danach {Level(whole, to, to + 8):F1}");
        }
        text.AppendLine().AppendLine($"Länge {Clock(whole.Length / (double)Rate)}, Spitze {whole.Max(Math.Abs):F2}");
        return text.ToString();
    }

    private static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    private static async Task<float[]> Alone(Clip clip, StemService stems)
    {
        Clip alone = clip.Copy();
        (alone.Volume, alone.Bass) = (new Curve(), new Band());
        var mix = new Mix { Clips = [alone] };
        await stems.Finish(mix.Clips, null, default);
        return Render(MixPlan.Create(mix, stems));
    }

    private static float[] Render(MixPlan plan)
    {
        var renderer = new MixRenderer(Rate);
        var left = new float[(int)(plan.Length * Rate)];
        var block = new float[1024];
        for (int at = 0; at < left.Length; at += 512)
        {
            renderer.Render(plan, at, block);
            for (int i = 0; i < 512 && at + i < left.Length; i++) left[at + i] = (block[i * 2] + block[i * 2 + 1]) / 2;
        }
        return left;
    }

    private static double Level(float[] sound, double from, double to)
    {
        Span<float> part = sound.AsSpan((int)(Math.Max(0, from) * Rate)..(int)Math.Min(sound.Length, to * Rate));
        double mean = 0, sum = 0;
        foreach (float s in part) mean += s;
        mean /= part.Length;
        foreach (float s in part) sum += (s - mean) * (s - mean);
        return 10 * Math.Log10(sum / part.Length + 1e-12);
    }

    /// <summary>How far the second must be moved for its attacks to fall best on those of the first.</summary>
    private static (double Lag, double Match, double AtZero) Lag(float[] a, float[] b, double from, double to, double beat)
    {
        double[] x = Attacks(a, from, to), y = Attacks(b, from, to);
        int most = (int)(beat / 2 * Rate / Hop), best = 0;
        double Match(int lag)
        {
            double sum = 0, xx = 0, yy = 0;
            for (int i = most; i < Math.Min(x.Length, y.Length) - most; i++)
                (sum, xx, yy) = (sum + x[i] * y[i - lag], xx + x[i] * x[i], yy + y[i - lag] * y[i - lag]);
            return sum / Math.Sqrt(xx * yy + 1e-12);
        }
        for (int lag = -most; lag <= most; lag++)
            if (Match(lag) > Match(best)) best = lag;
        return (best * Hop / (double)Rate, Match(best), Match(0));
    }

    /// <summary>The rise of the loudness, smoothed over about 15 ms, without its mean.</summary>
    private static double[] Attacks(float[] sound, double from, double to)
    {
        int first = (int)(from * Rate / Hop), count = (int)((to - from) * Rate / Hop);
        double Energy(int hop)
        {
            double sum = 0;
            for (int i = Math.Max(1, hop * Hop); i < Math.Min(sound.Length, (hop + 2) * Hop); i++)
                sum += Math.Pow(sound[i] - sound[i - 1], 2);
            return Math.Log(sum + 1e-5);
        }
        double[] rises = [.. Enumerable.Range(first, count).Select(h => Math.Max(0, Energy(h + 1) - Energy(h - 1)))];
        double[] smooth = [.. rises.Select((_, i) => (rises[Math.Max(0, i - 1)] + rises[i] + rises[Math.Min(count - 1, i + 1)]) / 3)];
        double mean = smooth.Average();
        return [.. smooth.Select(v => v - mean)];
    }
}
