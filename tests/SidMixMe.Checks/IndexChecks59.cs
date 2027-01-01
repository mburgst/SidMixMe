using System.Diagnostics;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class IndexChecks59
{
    internal static async Task Run(Action<string, bool> check, string folder, StemService stems)
    {
        byte[] data = MixChecks.Tune(true, 26);
        var cuts = new List<SidRecording>();
        var continuous = SidRecording.Record(data, 1, 92, C64Roms.None);
        var progressive = SidRecording.Record(data, 1, 92, C64Roms.None, default, cuts.Add);
        check("30 s and 90 s snapshots retain the original clock and unmodified final bus log",
            cuts.Count == 2 && Math.Abs(cuts[0].Seconds - 30) < 0.001 && Math.Abs(cuts[1].Seconds - 90) < 0.001 &&
            cuts.All(part => continuous.Writes.AsSpan(0, part.Writes.Length).SequenceEqual(part.Writes)) &&
            continuous.EndCycle == progressive.EndCycle && continuous.Writes.SequenceEqual(progressive.Writes));
        string tune = Path.Combine(folder, "progress.sid");
        File.WriteAllBytes(tune, data);
        using var facts = new TuneFacts(stems, (_, _) => 92, default);
        var stages = new List<string>();
        var sound = ChipSound.Default with { Engine = SoundEngine.SidLite };
        var detail = await facts.Analyse(tune, 1, 92, sound, grid => stages.Add("grid"),
            estimate => stages.Add(estimate.Bpm is > 110 and < 120 ? "early" : "missing"));
        check("a long setlist tune yields provisional BPM, full grid and then sections",
            stages.SequenceEqual(["early", "grid"]) && detail.Sections is not null &&
            detail.Bpm == TuneAnalysis.Of(cuts[1]).Bpm);

        var cache = new AnalysisCache(stems.MachineId, Path.Combine(folder, "index-test"));
        var id = new AnalysisCache.Key(detail.ContentId!, 1, 92, true, sound);
        var gridKey = new AnalysisCache.Key(detail.ContentId!, 1, 90, false, null);
        await cache.Find(tune, gridKey, () => Task.FromResult(TuneAnalysis.Of(cuts[1])));
        await cache.Find(tune, id, () => Task.FromResult(detail));
        string local = Path.Combine(cache.Folder, "personal.txt");
        File.WriteAllText(local, "Keep");
        var warm = new AnalysisCache(stems.MachineId, Path.Combine(folder, "index-test"));
        var index = await warm.Loaded;
        check("compact index loads only the grid until details are requested",
            index.Count == 1 && warm.Peek(gridKey) != null && warm.Peek(id) == null &&
            await warm.Find(tune, id, () => throw new InvalidOperationException("Should reuse details")) == detail);
        var other = new AnalysisCache("other-machine", Path.Combine(folder, "index-test"));
        check("a different machine never borrows the old grid or sections",
            (await other.Loaded).Count == 0 && !other.Contains(gridKey) && !other.Contains(id));
        string sidecar = Directory.GetFiles(cache.Folder, "*.detail").Single();
        byte[] broken = File.ReadAllBytes(sidecar);
        broken[^1] ^= 1;
        File.WriteAllBytes(sidecar, broken);
        int repairs = 0;
        var again = new AnalysisCache(stems.MachineId, Path.Combine(folder, "index-test"));
        var complete = new TaskCompletionSource<TuneAnalysis>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<TuneAnalysis> Repair() => again.Find(tune, id, () =>
        {
            Interlocked.Increment(ref repairs);
            return complete.Task;
        });
        var requests = Enumerable.Range(0, 6).Select(_ => Repair()).ToArray();
        complete.SetResult(detail);
        var measurements = await Task.WhenAll(requests);
        check("a damaged detail file is recomputed without invalidating the browser index",
            repairs == 1 && measurements.All(m => ReferenceEquals(m, measurements[0])) && measurements[0] == detail &&
            again.Contains(gridKey) && !File.ReadAllBytes(sidecar).SequenceEqual(broken));
        // A corrupt complete record in the middle must not hide a later song.
        byte[] intact = File.ReadAllBytes(again.Index);
        byte[] bad = (byte[])intact.Clone();
        bad[^1] ^= 1;
        var later = gridKey with { Song = 3 };
        using (var append = File.Open(again.Index, FileMode.Append, FileAccess.Write))
        {
            append.Write(bad);
            AnalysisCache.WriteGrid(append, tune, later, again.Peek(gridKey)!);
        }
        var restored = new AnalysisCache(stems.MachineId, Path.Combine(folder, "index-test"));
        var restoredGroups = await restored.Loaded;
        check("checksum repair removes only the broken record and groups subtunes into one path",
            restoredGroups.Count == 1 && restoredGroups[0].Items.Count == 2 &&
            restored.Contains(gridKey) && restored.Contains(later) && new FileInfo(restored.Index).Length == 2 * intact.Length);
        again.Clear();
        check("clearing analysis removes only generated records",
            !again.Contains(gridKey) && !File.Exists(sidecar) && !File.Exists(cache.Index) && File.ReadAllText(local) == "Keep");

        string rendered = Path.Combine(folder, "valid.stems");
        StemSet.Save(rendered, new StemData([new short[500], new short[500], new short[500], new short[500]], [false], 1, 500));
        byte[] altered = File.ReadAllBytes(rendered);
        altered[^2] ^= 1;
        string damaged = Path.Combine(folder, "changed.stems");
        File.WriteAllBytes(damaged, altered);
        check("a changed sample invalidates a same-length cached stem",
            StemSet.TryOpen(rendered) != null && StemSet.TryOpen(damaged) == null);
    }

    // No directory scan or audio device needed. Include the number of opened
    // paths separately from the number of indexed songs (four per file).
    public static int Benchmark()
    {
        foreach (int count in new[] { 10_000, 50_000, 100_000 })
        {
            string root = Path.Combine(AppFolders.Data, $"benchmark-{count}");
            var empty = new AnalysisCache("benchmark", root);
            empty.Loaded.GetAwaiter().GetResult();
            Directory.CreateDirectory(empty.Folder);
            using (var stream = new FileStream(empty.Index, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                for (int i = 0; i < count; i++)
                {
                    string hash = (i / 4).ToString("x32");
                    var key = new AnalysisCache.Key(hash, i % 4 + 1, 90, false, null);
                    AnalysisCache.WriteGrid(stream, $"MUSICIANS/A/Test/{i / 4}.sid", key,
                        new TuneAnalysis(80 + i % 80, 0.1, "Am", 0) { ContentId = hash });
                }
            long start = GC.GetTotalAllocatedBytes(true);
            var timer = Stopwatch.StartNew();
            var reader = new AnalysisCache("benchmark", root);
            var files = reader.Loaded.GetAwaiter().GetResult();
            double loaded = timer.Elapsed.TotalMilliseconds;
            int matches = files.Sum(f => f.Items.Count(it => it.Grid.Bpm is >= 120 and < 136 && it.Grid.Key == "Am"));
            double filtered = timer.Elapsed.TotalMilliseconds;
            long allocated = GC.GetTotalAllocatedBytes(true) - start;
            Console.WriteLine($"songs={count} paths={files.Count} matches={matches} loadMs={loaded:F1} " +
                $"throughFirstFilterMs={filtered:F1} bytesAllocated={allocated} indexBytes={new FileInfo(reader.Index).Length}");
            if (files.Count != count / 4 || matches != count / 5) return 1;
        }
        return OperatingSystem.IsLinux() ? SampleChecks514.Benchmark() : 0;
    }
}
