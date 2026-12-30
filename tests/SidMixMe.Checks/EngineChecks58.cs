using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class EngineChecks58
{
    public static async Task Run(Action<string, bool> check, string folder)
    {
        Directory.CreateDirectory(folder);
        byte[] data = MixChecks.Tune(beat: true);
        const double seconds = 3.141;
        var storage = new StemCache(folder, _ => false) { Limit = 1 << 20 };
        var clock = Stopwatch.StartNew();
        var cold = new RecordingCache(folder, storage, C64Roms.None);
        var source = cold.Get(data, 1, seconds, default);
        double coldMs = clock.Elapsed.TotalMilliseconds;
        string path = Directory.GetFiles(folder, "*.sidrec").Single();
        var warm = new RecordingCache(folder, storage, C64Roms.None);
        clock.Restart();
        var read = warm.Get(data, 1, seconds, default);
        double warmMs = clock.Elapsed.TotalMilliseconds;
        check("compressed register captures survive a new reader with identical metadata and bus writes",
            warm.Hits == 1 && read.EndCycle == source.EndCycle && read.StartCycle == source.StartCycle &&
            read.CpuHz == source.CpuHz && read.Song == source.Song && read.Songs == source.Songs &&
            read.Chips.SequenceEqual(source.Chips) && read.HasOpl == source.HasOpl && read.Writes.SequenceEqual(source.Writes));
        Console.WriteLine($"Register capture {coldMs:F1} ms, reload {warmMs:F1} ms, {new FileInfo(path).Length} bytes on disk");

        File.WriteAllBytes(path, [1, 2, 3]);
        var recovered = warm.Get(data, 1, seconds, default);
        _ = warm.Get(data, 1, seconds, default);
        check("a damaged entry is regenerated atomically", recovered.Writes.SequenceEqual(source.Writes) &&
            warm.Hits == 2 && !Directory.EnumerateFiles(folder, "*.tmp").Any());
        _ = warm.Get(MixChecks.Tune(true, 23), 1, seconds, default);
        _ = warm.Get(data, 1, seconds + 0.1, default);
        _ = warm.Get(data, 0, seconds, default);
        var other = new RecordingCache(folder, storage, new C64Roms(null, null, new byte[4096]));
        _ = other.Get(data, 1, seconds, default);
        check("source changes, duration, song and C64 ROMs isolate disk entries", warm.Hits == 2 && other.Hits == 0 &&
            Directory.EnumerateFiles(folder, "*.sidrec").Count() == 5);
        storage.Limit = 0;
        await storage.Refresh();
        check("register files share the stem disk budget", !Directory.EnumerateFiles(folder).Any());

        await CheckMachineStems(check, folder, data);
        CheckStreaming(check, source);
        CheckProfiles(check, source);
    }

    private static async Task CheckMachineStems(Action<string, bool> check, string folder, byte[] data)
    {
        string file = Path.Combine(folder, "machine.sid");
        File.WriteAllBytes(file, data);
        var clip = new Clip
        {
            File = file, Song = 1, Length = 0.417, Out = 0.417, Speed = 1.03, KeepPitch = true,
            Sound = ChipSound.Default with { Engine = SoundEngine.SidLite }
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        async Task<int> Render(C64Roms roms)
        {
            using var stems = new StemService(roms, Player.SampleRate);
            await stems.Finish([clip], null, timeout.Token);
            return Directory.GetFiles(SidMixMe.AppFolders.Cache, "*.stems").Length;
        }
        int first = await Render(C64Roms.None);
        int warm = await Render(C64Roms.None);
        int changed = await Render(new C64Roms(null, null, new byte[4096]));
        check("both original and pitch-preserving stems reuse the same ROMs and invalidate changed ROMs",
            first == warm && changed == first + 2);
    }

    private static void CheckStreaming(Action<string, bool> check, SidRecording source)
    {
        var recording = new SidRecording
        {
            CpuHz = source.CpuHz, StartCycle = source.StartCycle, EndCycle = source.EndCycle,
            Chips = [SidModel.Mos6581, SidModel.Mos8580, SidModel.Mos6581],
            Writes = [.. source.Writes.SelectMany(write => Enumerable.Range(0, 3).Select(i => write with { Chip = (byte)i }))]
        }.With(ChipSound.Default with { Engine = SoundEngine.SidLite });
        var clock = Stopwatch.StartNew();
        long start = GC.GetAllocatedBytesForCurrentThread();
        short[][] full = [.. Enumerable.Range(0, 3).Select(c => recording.Render(c, 7, LoudnessMeter.Rate))];
        double[] a = [], b = [];
        var reference = LoudnessMeter.Measure(full, recording.Seconds, default, values => a = values);
        long oldBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        double oldMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        start = GC.GetAllocatedBytesForCurrentThread();
        int at = 0;
        bool identical = true;
        var measured = LoudnessMeter.Measure(recording, default, values => b = values, (block, length) =>
        {
            for (int c = 0; c < block.Length; c++)
                identical &= block[c].AsSpan(0, length).SequenceEqual(full[c].AsSpan(at, length));
            at += length;
        });
        long newBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Console.WriteLine($"3-SID measurement, whole PCM {oldBytes} B / {oldMs:F1} ms, streamed {newBytes} B / {clock.Elapsed.TotalMilliseconds:F1} ms");
        check("streaming preserves 3-SID PCM, LUFS, peak, boundaries and every 100 ms level",
            identical && at == full[0].Length && reference == measured && a.SequenceEqual(b));
        check("streaming avoids the full three-chip PCM allocation", oldBytes - newBytes > full[0].Length * 4);
        using var cancel = new CancellationTokenSource();
        bool stopped = false;
        try { LoudnessMeter.Measure(recording, cancel.Token, null, (_, _) => cancel.Cancel()); }
        catch (OperationCanceledException) { stopped = true; }
        check("a running measurement cancels between blocks", stopped);
    }

    private static void CheckProfiles(Action<string, bool> check, SidRecording source)
    {
        int Workers(RenderProfile profile, bool playing = false, bool pressure = false) =>
            RenderBudget.Workers(profile, 8, playing, pressure);
        check("adaptive render profiles reserve playback capacity and back off under pressure",
            Workers(RenderProfile.Eco) == 2 && Workers(RenderProfile.Balanced) == 7 &&
            Workers(RenderProfile.Performance) == 8 && Workers(RenderProfile.Live, true) == 1 &&
            Workers(RenderProfile.Balanced, true) == 6 && Workers(RenderProfile.Balanced, true, true) == 3 &&
            RenderBudget.Workers(RenderProfile.Balanced, 1, true, true) == 1);
        var budget = new RenderBudget { Profile = RenderProfile.Live };
        budget.Observe(true, false);
        int[] steps = new int[4];
        bool fair = true;
        RenderPool.Run(4, budget, default, track =>
        {
            steps[track]++;
            fair &= steps.Max() - steps.Min() <= 1;
            return steps[track] < 4;
        });
        check("one rendering thread advances every growing track", fair && steps.All(s => s == 4));
        var tune = source.With(ChipSound.Default with { Engine = SoundEngine.SidLite });
        var live = SidStems.Render(tune, 44100, null, null, null, default, _ => { }, budget);
        budget.Profile = RenderProfile.Performance;
        budget.Observe(false, false);
        var offline = SidStems.Render(tune, 44100, null, null, null, default, null, budget);
        check("single-threaded live and parallel offline renders are sample-identical", live.Length == offline.Length &&
            live.Tracks.Zip(offline.Tracks).All(pair => pair.First.AsSpan(0, live.Length).SequenceEqual(pair.Second.AsSpan(0, offline.Length))));
    }
}
