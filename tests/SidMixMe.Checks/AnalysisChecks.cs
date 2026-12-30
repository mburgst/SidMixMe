using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class AnalysisChecks
{
    internal static async Task Run(Action<string, bool> check, string folder, StemService stems)
    {
        await LibraryScanChecks.Run(check, folder, stems);
        await IndexChecks59.Run(check, folder, stems);
        SectionChecks56.Run(check);
        StructureChecks57.Run(check);
        const int rate = LoudnessMeter.Rate;
        static short[] Tone(double amplitude, int hz, int silent = 0)
        {
            var samples = new short[(3 + silent) * rate];
            for (int i = 0; i < 3 * rate; i++)
                samples[i] = (short)Math.Round(amplitude * 32768 * Math.Sin(2 * Math.PI * hz * i / rate));
            return samples;
        }
        var a = LoudnessMeter.Measure([Tone(0.1, 1000)], 3, default);
        var b = LoudnessMeter.Measure([Tone(0.2, 1000)], 3, default);
        var gated = LoudnessMeter.Measure([Tone(0.1, 1000, 5)], 8, default);
        var bass = LoudnessMeter.Measure([Tone(0.1, 30)], 3, default);
        check($"K-weighted stereo 1 kHz, -20 dBFS: {a.Loudness:F2} LUFS, peak {a.Peak:F3}",
            a.Loudness is > -20.1 and < -19.9 && a.Peak is > 0.099 and < 0.101
            && b.Loudness - a.Loudness is > 6 and < 6.04 && bass.Loudness < a.Loudness - 5);
        check("gating ignores silence, preserving the end of a sustained note",
            gated.Last is >= 3 and <= 3.2 && gated.Loudness - a.Loudness is > -0.4 and <= 0.01
            && LoudnessMeter.Measure([new short[rate]], 1, default).Loudness is null);

        Clip Tune(string file, double tempo, double loudness = -20, double peak = 0.2, double length = 100) =>
            new() { File = file, Bpm = tempo, Key = "Am", Length = length, Out = length, Song = 1,
                Analysis = new TuneAnalysis(tempo, 0, "Am", 0) { Loudness = loudness, Peak = peak, MusicEnd = length } };
        Clip soft = Tune("a", 120, -23, 0.15), loud = Tune("b", 120, -15, 0.45);
        soft.Gain = 0.6;
        soft.Volume.Add(20, 0.5);
        soft.Tracks.Add(new Track { Gain = 0.7 });
        var options = new AutoMixOptions(MaxTempoPercent: 6, LevelVolumes: true);
        var plain = AutoMix.Build([soft, loud], options with { LevelVolumes = false }).Clips;
        var made = AutoMix.Build([soft, loud], options).Clips;
        check("fixed correction preserves manual faders, curves, dynamics and source entries",
            made[0].SourceId == soft.Id && made[0].LevelDb - made[1].LevelDb == 8
            && made[0].Gain == 0.6 && made[0].Tracks[0].Gain == 0.7
            && made[0].Volume.Points.SequenceEqual(plain[0].Volume.Points) && soft.LevelDb == 0 && plain.All(c => c.LevelDb == 0));
        check("peaks leave room for the other tune throughout a blend",
            made.Sum(c => c.Analysis!.Peak * c.LevelFactor) <= 0.900001);
        var mix = new Mix { Clips = made, Gain = 0.65, Options = options };
        string saved = mix.ToJson();
        Mix loaded = Mix.FromJson(saved);
        check("correction survives save and reopen without a cache, including master volume",
            loaded.ToJson() == saved && loaded.Clips[0].Analysis is null && loaded.Clips[0].LevelFactor == made[0].LevelFactor
            && loaded.Gain == 0.65 && loaded.Options == options);
        loud.SkipLeveling = true;
        check("opt-out is independent for each entry", AutoMix.Build([soft, loud], options).Clips is [{ LevelDb: > 0 }, { LevelDb: 0 }]);
        loud.SkipLeveling = false;
        Clip tiny = Tune("tiny", 120, length: 0.8), slow = Tune("slow", 94);
        var report = AutoMix.Estimate([soft, loud, slow, tiny], options);
        var built = AutoMix.Build([soft, loud, slow, tiny], options).Clips;
        check("rating and duration use the actual planner, including a failed match and an impossible overlap",
            Math.Abs(report.Seconds - built.Max(MixPlan.EndOf)) < 1e-8 && report.Transitions is
            [{ Score: >= 75, Overlap: > 10 }, { Score: < 45, Overlap: > 0 and <= 3.01 }, { Score: < 45, Overlap: 0 }]
            && report.Transitions[1].Reason.Contains("6%"));
        Clip first = Tune("first", 120), bridge = Tune("bridge", 108);
        var order = AutoMix.InBestOrder([first, Tune("far", 98), bridge], options);
        check("a bridge inside the allowed tempo range avoids a free fade", order[1] == bridge
            && AutoMix.Estimate(order, options).Transitions.All(t => t.Overlap > 3));
        Clip pinned = first.Copy();
        pinned.Pinned = true;
        Clip alternative = Tune("first", 120);
        alternative.Song = 2;
        Clip[] list = [first, first.Copy(), pinned, alternative, slow, bridge];
        var sorted = AutoMix.InBestOrder(list, options);
        check("keeps the first and pinned slots, separates repeated tunes and distinguishes subtunes",
            sorted[0] == first && sorted[2] == pinned && sorted.ToHashSet().SetEquals(list)
            && !sorted.Zip(sorted.Skip(1)).Any(p => p.First.File == p.Second.File && p.First.Song == p.Second.Song));
        var longList = Enumerable.Range(0, 45).Select(i => Tune($"{i % 9}", 100 + i)).ToArray();
        longList[3].Pinned = true;
        var longer = AutoMix.InBestOrder(longList, options);
        check("the large-list search keeps pins and avoids repeated neighbours", longer[3] == longList[3]
            && longer.ToHashSet().SetEquals(longList) && longer.Zip(longer.Skip(1)).All(p => p.First.File != p.Second.File));

        string file = Path.Combine(folder, "analysis.sid");
        static byte[] Sid(byte frames)
        {
            byte[] sid = MixChecks.Tune(true, frames);
            sid[15] = 2;
            return sid;
        }
        File.WriteAllBytes(file, Sid(24));
        DateTime written = File.GetLastWriteTimeUtc(file);
        var sound = new ChipSound { Engine = SoundEngine.SidLite };
        TuneAnalysis initial;
        string cache;
        using (var facts = new TuneFacts(stems, (_, _) => 12, default))
        {
            cache = facts.Cache.Index;
            TuneAnalysis? quick = null;
            bool published = false;
            void Early(TuneAnalysis grid)
            {
                quick = grid;
                published = facts.Get(file, 1) == new TuneFact(grid.Bpm, grid.Key);
            }
            var both = await Task.WhenAll(facts.Analyse(file, 1, 12, sound, Early), facts.Analyse(file, 1, 12, sound, Early));
            check("browser and setlist share the register grid before the full measurement",
                published && quick is { ContentId: not null, Loudness: null, Sections: null } &&
                quick.ContentId == both[0].ContentId && quick.Bpm == both[0].Bpm && both[0].Loudness is not null);
            initial = both[0];
            check("one detailed analysis including sections shared by duplicate requests", ReferenceEquals(initial, both[1])
                && initial.Sections?.At(5) is { Stable: true }
                && initial is { Bpm: > 120 and < 130, Peak: > 0, Loudness: not null, Confidence: > 0.8 }
                && initial.Entry < initial.Exit && initial.Exit <= initial.MusicEnd && initial.MusicEnd <= 12.1);
            facts.Want(file, 2);
            check("the selected subtune has independent browser results",
                SpinWait.SpinUntil(() => facts.Get(file, 2) != null, TimeSpan.FromSeconds(15)) && facts.Get(file)?.Bpm == initial.Bpm);
        }
        byte[] intact = File.ReadAllBytes(cache);
        File.AppendAllText(cache, "{broken}\n");
        using var again = new TuneFacts(stems, (_, _) => 12, default);
        check("cached browser results available before any page is requested",
            SpinWait.SpinUntil(() => again.Get(file)?.Bpm == initial.Bpm, TimeSpan.FromSeconds(15)));
        bool intermediate = false;
        var cached = await again.Analyse(file, 1, 12, sound, _ => intermediate = true);
        check("a cached full measurement skips the preliminary result", !intermediate);
        check("persistent measurement survives a damaged index tail", initial == cached);
        byte[] repaired = File.ReadAllBytes(cache);
        check($"the repaired index preserves every intact byte ({repaired.Length} vs {intact.Length})",
            repaired.AsSpan().SequenceEqual(intact));
        var shorter = await again.Analyse(file, 1, 6, sound);
        var changed = await again.Analyse(file, 1, 12, sound with { Chip = ChipChoice.Mos6581 });
        check("duration and chip setup are part of the key", shorter.MusicEnd <= 6.1 && shorter != cached && !ReferenceEquals(changed, cached));
        File.WriteAllBytes(file, Sid(29));
        File.SetLastWriteTimeUtc(file, written);
        var replaced = await again.Analyse(file, 1, 12, sound);
        check("same-size, same-date replacements invalidate the analysis, recording and browser index",
            replaced.ContentId != initial.ContentId && replaced.Bpm is > 98 and < 110 && again.Get(file)?.Bpm == replaced.Bpm
            && again.Get(file, 2) is null && Math.Abs(TuneAnalysis.Of(await stems.Record(file, 1, 12)).Bpm!.Value - replaced.Bpm.Value) < 0.1);
    }
}
