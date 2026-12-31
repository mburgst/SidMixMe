using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Files;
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
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            recordingMs, gridMs, timing.ChipSetupMs, timing.EmulationMs, timing.OnsetsMs, timing.MeterMs,
            timing.RhythmMs, timing.SectionsMs, analysisMs, analysisBytes,
            result.Bpm, result.FirstBeat, result.Loudness, result.Peak
        }));
        return result.Loudness.HasValue && result.Peak > 0 && timing.EmulationMs > 0 ? 0 : 1;
    }

    private static string At(string name) => Path.Combine(AppFolders.Data, name);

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
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            from, to, fullMs, rangeMs = timer.ElapsedMilliseconds, prepared, bytes,
            exact, audible, pcmSha256 = Convert.ToHexString(hash.GetHashAndReset())
        }));
        return exact && audible && prepared == 1 ? 0 : 1;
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
    }
}
