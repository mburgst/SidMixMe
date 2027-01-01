using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class EngineChecks512
{
    internal static int Analysis()
    {
        byte[] sid = MixChecks.Tune(beat: true, frames: 25);
        var timer = Stopwatch.StartNew();
        var recording = SidRecording.Record(sid, 1, 120, C64Roms.None);
        double recordingMs = timer.Elapsed.TotalMilliseconds;
        var timing = new AnalysisTiming();
        long allocated = GC.GetTotalAllocatedBytes(true);
        timer.Restart();
        var grid = TuneAnalysis.Of(recording);
        double gridMs = timer.Elapsed.TotalMilliseconds;
        var result = grid.Measure(recording, default, timing);
        double analysisMs = timer.Elapsed.TotalMilliseconds;
        long analysisBytes = GC.GetTotalAllocatedBytes(true) - allocated;
        // Prepare the same verified original a previously played tune leaves
        // behind. Include opening the mapped data in the warm measurement.
        string file = At("analysis.sid");
        File.WriteAllBytes(file, sid);
        var clip = new Clip { File = file, Song = 1, Length = 120, Out = 120 };
        using (var first = new StemService(C64Roms.None, LoudnessMeter.Rate))
            first.FinalSounds([clip], null, default).GetAwaiter().GetResult();
        var warm = new AnalysisTiming();
        using var stems = new StemService(C64Roms.None, LoudnessMeter.Rate);
        timer.Restart();
        var pcm = stems.VerifiedOriginal(stems.Identify(file, sid), 1, 120, null);
        var measured = TuneAnalysis.Of(recording).Measure(recording, default, warm, verified: pcm);
        double verifiedMs = timer.Elapsed.TotalMilliseconds;
        bool identical = JsonSerializer.Serialize(result) == JsonSerializer.Serialize(measured);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            recordingMs, gridMs, timing.ChipSetupMs, timing.EmulationMs, timing.OnsetsMs, timing.MeterMs,
            timing.RhythmMs, timing.SectionsMs, analysisMs, analysisBytes,
            verifiedMs, warm.ReusedPcm, identical,
            result.Bpm, result.FirstBeat, result.Loudness, result.Peak
        }));
        return result.Loudness.HasValue && result.Peak > 0 && timing.EmulationMs > 0 && warm.ReusedPcm && identical ? 0 : 1;
    }

    // Each run uses different header bytes to avoid both disk caches but
    // writes exactly the same registers. Alternate trial order after warm-up.
    internal static async Task<int> Playable()
    {
        const int tunes = 4;
        int slots = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        async Task<(double Elapsed, double Analysis, string Hash, int Hits)> Run(int pass, bool reuse, double duration)
        {
            using var stems = new StemService(C64Roms.None, Player.SampleRate);
            if (!reuse) stems.Mixed.Budget = 0;
            using var facts = new TuneFacts(stems, (_, _) => duration, default);
            await facts.Cache.Loaded;
            Clip[] clips = [.. Enumerable.Range(0, tunes).Select(i =>
            {
                string file = At($"playable-{pass}-{i}.sid");
                byte[] sid = MixChecks.Tune(true, (byte)(21 + i));
                sid[0x16] = (byte)('A' + pass * tunes + i);
                File.WriteAllBytes(file, sid);
                return new Clip
                {
                    File = file, Song = 1, Length = duration, Out = duration, Start = duration * i,
                    Sound = i % 2 == 0 ? null : ChipSound.Default with { DigiBoost = true }
                };
            })];
            var timer = Stopwatch.StartNew();
            await Parallel.ForEachAsync(clips, new ParallelOptions { MaxDegreeOfParallelism = slots }, async (clip, _) =>
            {
                clip.Analysis = await facts.Analyse(clip.File, 1, duration, clip.Sound);
                clip.Bpm = clip.Analysis.Bpm;
            });
            double analysis = timer.Elapsed.TotalMilliseconds;
            var ready = await stems.FinalSounds(clips, null, default);
            timer.Stop();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var clip in clips)
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(clip.Analysis! with { ContentId = null }));
            foreach (var status in ready)
            {
                if (status.Sound is not { IsLive: false } sound || !status.IsFinal)
                    throw new InvalidOperationException("Setlist not fully playable.");
                for (int i = 0; i < sound.TrackCount; i++)
                {
                    using var read = sound.ReadTrack(i);
                    hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(read.Samples));
                }
            }
            return (timer.Elapsed.TotalMilliseconds, analysis, Convert.ToHexString(hash.GetHashAndReset()), stems.Mixed.Hits);
        }
        await Run(0, true, 1.5);
        var a = await Run(1, false, 12);
        var b = await Run(2, true, 12);
        var c = await Run(3, true, 12);
        var d = await Run(4, false, 12);
        double separateMs = (a.Elapsed + d.Elapsed) / 2, sharedMs = (b.Elapsed + c.Elapsed) / 2;
        bool identical = a.Hash == b.Hash && a.Hash == c.Hash && a.Hash == d.Hash;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            playableTunes = tunes, slots, separateAnalysisMs = (a.Analysis + d.Analysis) / 2,
            sharedAnalysisMs = (b.Analysis + c.Analysis) / 2,
            separateMs, sharedMs, savedPercent = 100 * (1 - sharedMs / separateMs),
            identical, hits = b.Hits + c.Hits, analysisAndPcm = b.Hash
        }));
        return identical && b.Hits == tunes && c.Hits == tunes ? 0 : 1;
    }

    private static string At(string name) => Path.Combine(AppFolders.Data, name);

    private static Clip Insert(Clip host, string file, bool layer, double offset, double seconds) => new()
    {
        File = file, Song = 1, Length = 3.25, Start = host.Start + offset, Out = seconds, Lane = 2,
        Sample = new DjSample(host.Id, 1, offset, offset + seconds) { Layer = layer },
        Tracks = [new Track { Loop = new VoiceLoop(0, 0.6, seconds) { CrossfadeMs = 4 } },
            new Track { Mute = true }, new Track { Mute = true }, new Track { Mute = true }],
        Volume = new Curve { Points = [new(0, 0), new(0.1, 0.8), new(seconds - 0.1, 0.8), new(seconds, 0)] }
    };

    internal static async Task<int> Range()
    {
        // Sixty overlapping clips with six distinct SID sources. Each uses
        // a short generated signal and a real tune loop, with no silent skip.
        var mix = new Mix { Gain = 8 };
        for (int minute = 0; minute < 60; minute++)
        {
            int group = minute / 10;
            string file = At($"pulse-{group}.sid");
            if (minute % 10 == 0)
                File.WriteAllBytes(file, MixChecks.Tune(true, (byte)(21 + group)));
            mix.Clips.Add(new Clip
            {
                File = file, Song = 1, Start = 60 * minute, Length = 3.25,
                Loop = new TuneLoop(0.1, 3.1, 21), Out = minute == 59 ? 60 : 61.2,
                Bpm = 125, Filter = -0.22, Mid = new Band { Gain = 1.15 },
                Volume = new Curve { Points = [new(0, 0.78), new(60, 1.1)] },
                FadeOut = minute == 59 ? null : new BlendMark(59, 61.2, Echo: true)
            });
        }
        string donor = At("dj-donor.sid");
        File.WriteAllBytes(donor, MixChecks.Tune(true, 18));
        foreach (var host in mix.Clips.ToArray())
        {
            mix.Clips.Add(Insert(host, donor, false, 5, 3));
            mix.Clips.Add(Insert(host, donor, true, 28, 3));
        }
        File.WriteAllText(At("hour.json"), mix.ToJson());
        var timer = Stopwatch.StartNew();
        using (var stems = new StemService(C64Roms.None, Player.SampleRate))
            await MixExport.ToFile(mix, stems, At("hour.wav"), null, default);
        timer.Stop();

        // New process, same isolated test profile. CheckRun cleans it once
        // both processes have exited and all mapped stems are closed.
        var start = CheckRun.Prebuilt();
        start.ArgumentList.Add("--range-tail");
        start.ArgumentList.Add(timer.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot restart the range test.");
        await child.WaitForExitAsync();
        return child.ExitCode;
    }

    internal static async Task<int> Tail(long fullMs)
    {
        var mix = Mix.FromJson(File.ReadAllText(At("hour.json")));
        const int from = 55 * 60, to = 60 * 60, bytesPerSecond = 6 * Player.SampleRate;
        var options = new AudioExportOptions(Range: new MixRange(from, to));
        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        var timer = Stopwatch.StartNew();
        await MixExport.ToFile(mix, stems, At("tail.wav"), options, null, default);
        timer.Stop();
        using var full = File.OpenRead(At("hour.wav"));
        using var tail = File.OpenRead(At("tail.wav"));
        long bytes = (long)(to - from) * bytesPerSecond;
        bool exact = full.Length == 44L + to * bytesPerSecond && tail.Length == 44 + bytes;
        full.Position = 44L + from * bytesPerSecond;
        tail.Position = 44;
        byte[] a = new byte[1 << 16], b = new byte[a.Length];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool audible = false;
        while (exact && tail.Position < tail.Length)
        {
            int count = (int)Math.Min(a.Length, tail.Length - tail.Position);
            full.ReadExactly(a, 0, count);
            tail.ReadExactly(b, 0, count);
            exact &= a.AsSpan(0, count).SequenceEqual(b.AsSpan(0, count));
            audible |= b.AsSpan(0, count).ContainsAnyExcept((byte)0);
            hash.AppendData(b, 0, count);
        }
        int prepared = stems.Status.Total;
        int exchanges = mix.Clips.Count(c => c.Sample is { Layer: false });
        int layers = mix.Clips.Count(c => c.Sample is { Layer: true });
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            from, to, fullMs, rangeMs = timer.ElapsedMilliseconds, prepared, bytes,
            exchanges, layers,
            exact, audible, pcmSha256 = Convert.ToHexString(hash.GetHashAndReset())
        }));
        bool compared = await DjInspectionChecks.Hour(mix, stems);
        return exact && audible && compared && prepared == 2 && exchanges == 60 && layers == 60 ? 0 : 1;
    }

    internal static async Task Check(Action<string, bool> check)
    {
        // One step crosses a buffer boundary. The first hop is discarded,
        // the next has exactly one change from the sum of both chip outputs.
        using (var changes = new TuneAnalysis.BeatChanges())
        {
            int hop = LoudnessMeter.Rate / 400;
            var first = new short[hop + 1];
            var left = new short[hop - 1];
            var right = new short[hop - 1];
            Array.Fill(left, (short)4096);
            Array.Fill(right, (short)12288);
            changes.Add([first, first], first.Length);
            changes.Add([left, right], left.Length);
            check("each chip contributes once to onset power across block boundaries",
                changes.Count == hop * 2 && changes.Values is [0, 0.25]);
        }

        string old = At("early.sid"), active = At("active.sid");
        File.WriteAllBytes(old, MixChecks.Tune(true, 23));
        File.WriteAllBytes(active, MixChecks.Tune(false));
        var mix = new Mix { Gain = 12, Clips = [
            new Clip { File = old, Song = 1, Length = 2, Out = 1.5 },
            new Clip { File = active, Song = 1, Length = 3, Start = 1.4, Out = 2.8, Filter = -0.25 }
        ] };
        var cut = new MixRange(2.812, 3.929);
        var options = new AudioExportOptions(Range: cut);
        using (var service = new StemService(C64Roms.None, Player.SampleRate))
            await MixExport.ToFile(mix, service, At("cold-cut.wav"), options, null, default);
        using (var fresh = new StemService(C64Roms.None, Player.SampleRate))
        {
            await MixExport.ToFile(mix, fresh, At("warm-cut.wav"), options, null, default);
            check("a validated checkpoint skips completed stems without changing the PCM", fresh.Status.Total == 1 &&
                fresh.Inspect(mix.Clips[0]).Sound is null && fresh.Inspect(mix.Clips[1]).Sound is not null &&
                FileChecks.ReadWav(At("cold-cut.wav")).SequenceEqual(FileChecks.ReadWav(At("warm-cut.wav"))));
        }

        // A byte change before the cut invalidates the proof, even with the
        // same size and timestamp. The early clip must be prepared again.
        DateTime stamp = File.GetLastWriteTimeUtc(old);
        File.WriteAllBytes(old, MixChecks.Tune(true, 24));
        File.SetLastWriteTimeUtc(old, stamp);
        using var changed = new StemService(C64Roms.None, Player.SampleRate);
        await MixExport.ToFile(mix, changed, At("updated-cut.wav"), options, null, default);
        check("a changed early SID forces full preparation", changed.Status.Total == 2 &&
            changed.Inspect(mix.Clips[0]).Sound is not null);

        string donor = At("insert.sid");
        File.WriteAllBytes(donor, MixChecks.Tune(true, 18));
        var host = new Clip { File = active, Song = 1, Length = 4, Out = 4, Filter = -0.3 };
        var insert = Insert(host, donor, false, 1, 2.8);
        var dj = new Mix { Clips = [host, mix.Clips[0], insert] };
        using (var cold = new StemService(C64Roms.None, Player.SampleRate))
            await MixExport.ToFile(dj, cold, At("duck.wav"), options, null, default);
        using (var warm = new StemService(C64Roms.None, Player.SampleRate))
        {
            await MixExport.ToFile(dj, warm, At("sparse.wav"), options, null, default);
            check("a DJ excerpt preserves the ducked voice and skips completed decks", warm.Status.Total == 2 &&
                warm.Inspect(mix.Clips[0]).Sound is null && warm.Inspect(insert).Sound is not null &&
                FileChecks.ReadWav(At("duck.wav")).SequenceEqual(FileChecks.ReadWav(At("sparse.wav"))));
        }

        // The loop is a host dependency even before the first sample starts.
        insert.Tracks[0].Loop = new VoiceLoop(0, 0.4, 2.8) { CrossfadeMs = 4 };
        using (var revised = new StemService(C64Roms.None, Player.SampleRate))
        {
            await MixExport.ToFile(dj, revised, At("loop.wav"), options, null, default);
            check("editing a replacement loop invalidates the checkpoint from its host's start",
                revised.Inspect(mix.Clips[0]).Sound is not null);
        }
        insert.Sample = insert.Sample! with { Layer = true };
        using (var layered = new StemService(C64Roms.None, Player.SampleRate))
        {
            await MixExport.ToFile(dj, layered, At("layer.wav"), options, null, default);
            check("changing a replacement to a layer restores the host and falls back to full preparation",
                layered.Inspect(mix.Clips[0]).Sound is not null &&
                !FileChecks.ReadWav(At("loop.wav")).SequenceEqual(FileChecks.ReadWav(At("layer.wav"))));
        }

        // Independent, doubled filter states are the reference for mono.
        var source = SidRecording.Record(MixChecks.Tune(true), 1, 2.013, C64Roms.None);
        var samples = source.Render(0, 7, LoudnessMeter.Rate);
        LiveStems? live = null;
        var solo = SidStems.Render(source, LoudnessMeter.Rate, null, null, null, default, s => live = s);
        check("one isolated voice is exactly the mixed SID when its register writes match",
            live?.ZeroRest?[0] == true && solo.Length == samples.Length &&
            solo.Tracks[0].AsSpan(0, solo.Length).SequenceEqual(samples) &&
            solo.Tracks[3].AsSpan(0, solo.Length).IndexOfAnyExcept((short)0) < 0);
        var boosted = source.With(ChipSound.Default with { DigiBoost = true });
        var split = SidStems.Render(boosted, LoudnessMeter.Rate, null, null, null, default, s => live = s);
        var whole = boosted.Render(0, 7, LoudnessMeter.Rate);
        check("digi boost keeps the full-chip signal independent",
            live?.ZeroRest?[0] == false && split.Length == whole.Length &&
            whole.Select((value, i) => (short)Math.Clamp(value - split.Tracks[0][i], short.MinValue, short.MaxValue))
                .SequenceEqual(split.Tracks[3].Take(whole.Length)));
        var l = new LoudnessMeter.Weight();
        var r = new LoudnessMeter.Weight();
        var expected = new List<double>();
        foreach (short[] block in samples.Chunk(LoudnessMeter.Rate / 10))
        {
            double total = 0;
            foreach (short sample in block)
                total += l.Energy(sample / 32768.0) + r.Energy(sample / 32768.0);
            expected.Add(total / block.Length);
        }
        double[] actual = [];
        var budget = new RenderBudget { Profile = RenderProfile.Live };
        budget.Observe(true, true);
        _ = LoudnessMeter.Measure(source, default, values => actual = values, budget: budget);
        check("single-SID energy matches two filters through the last partial block during playback",
            actual.Length > 20 && actual.SequenceEqual(expected));
        var pcm = StemSet.Save(At("verified.stems"), solo);
        var timing = new AnalysisTiming();
        _ = LoudnessMeter.Measure(source, default, values => actual = values, timing: timing, verified: pcm);
        check("verified original PCM yields identical K-weighted blocks", timing.ReusedPcm && actual.SequenceEqual(expected));
        solo.Tracks[3][0] = short.MaxValue;
        var clipped = StemSet.Save(At("clipped.stems"), solo);
        _ = LoudnessMeter.Measure(source, default, values => actual = values, timing: timing, verified: clipped);
        check("a saturated residual falls back to chip emulation", !timing.ReusedPcm && actual.SequenceEqual(expected));
        await Share514(source, boosted, samples, split, expected, check);
        await Migration(source, pcm, check);
    }

    private static async Task Share514(SidRecording source, SidRecording boosted, short[] samples,
        StemData split, List<double> energy, Action<string, bool> check)
    {
        var pool = new OriginalPcm();
        var budget = new RenderBudget { Profile = RenderProfile.Live };
        budget.Observe(true, true);
        using (var a = pool.Acquire("solo", source, false)!)
        using (var b = pool.Acquire("solo", source, true)!)
        {
            double[] levels = [];
            var measure = Task.Run(() => LoudnessMeter.Measure(source, default,
                x => levels = x, budget: budget, shared: a));
            var play = Task.Run(() => SidStems.Render(source, LoudnessMeter.Rate, null, null, null,
                default, _ => { }, budget, b));
            await Task.WhenAll(measure, play).WaitAsync(TimeSpan.FromSeconds(30));
            check("live playback and analysis share the original PCM under a one-thread budget",
                pool.Hits == 1 && levels.SequenceEqual(energy) && play.Result.Length == samples.Length &&
                play.Result.Tracks[0].AsSpan(0, samples.Length).SequenceEqual(samples));
        }
        check("shared audio returns its memory once stems are ready", pool.Bytes == 0);
        using (var analysis = pool.Acquire("boost", boosted, false)!)
            _ = LoudnessMeter.Measure(boosted, default, shared: analysis);
        using (var render = pool.Acquire("boost", boosted, true)!)
        {
            var cached = SidStems.Render(boosted, LoudnessMeter.Rate, null, null, null, default, _ => { }, budget, render);
            check("completed mixed PCM preserves all isolated voices and the residual",
                pool.Hits == 2 && split.Length == cached.Length &&
                split.Tracks.Index().All(p => p.Item.AsSpan(0, split.Length).SequenceEqual(cached.Tracks[p.Index].AsSpan(0, split.Length))));
        }
        pool.Budget = 1;
        check("out-of-budget requests keep streaming without allocating a whole chip",
            pool.Acquire("oversize", boosted, false) == null && pool.Bytes == 0);
    }

    private static async Task Migration(SidRecording source, StemSet pcm, Action<string, bool> check)
    {
        AnalysisCache Open() => new("migration", At("migration"));
        var cache = Open();
        var id = new AnalysisCache.Key(new string('f', 32), 1, source.Seconds, true, null);
        var grid = new TuneAnalysis(150, 0, "C", 0);
        var full = grid.Measure(source, default, verified: pcm);
        var old = await cache.Find("old.sid", id, () => Task.FromResult(full with { Patterns = null }));
        string current = Directory.GetFiles(cache.Folder, "*.bars.detail").Single();
        string legacy = current[..^".bars.detail".Length] + ".detail";
        File.Move(current, legacy);
        int analyses = 0, upgrades = 0;
        Task<TuneAnalysis> Analyse() { analyses++; return Task.FromResult(full); }
        Task<TuneAnalysis> Upgrade(TuneAnalysis saved)
        {
            upgrades++;
            return Task.FromResult(saved with { Patterns = DjPatterns.Measure(source, saved, default) });
        }
        var migrated = await Open().Find("old.sid", id, Analyse, upgrade: Upgrade);
        var loaded = await Open().Find("old.sid", id, Analyse, upgrade: Upgrade);
        check("legacy details gain DJ bars once without remeasuring beat or levels",
            analyses == 0 && upgrades == 1 && migrated.Patterns is { Valid: true } &&
            JsonSerializer.Serialize(loaded) == JsonSerializer.Serialize(migrated) &&
            JsonSerializer.Serialize(loaded with { Patterns = null }) == JsonSerializer.Serialize(old));
        File.Delete(current);
        byte[] bytes = File.ReadAllBytes(legacy);
        bytes[^1] ^= 1;
        File.WriteAllBytes(legacy, bytes);
        var repaired = Open();
        await repaired.Find("old.sid", id, Analyse, upgrade: Upgrade);
        check("corrupt legacy details require a full measurement", analyses == 1 && upgrades == 1 && File.Exists(current));
        string other = Path.Combine(cache.Folder, "personal.detail");
        File.WriteAllText(other, "keep");
        repaired.Clear();
        check("clearing analysis removes both formats while preserving unrelated files",
            !File.Exists(current) && !File.Exists(legacy) && File.Exists(other) && !repaired.Contains(id));
    }
}
