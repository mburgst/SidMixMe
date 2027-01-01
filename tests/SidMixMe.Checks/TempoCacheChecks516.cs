using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class TempoCacheChecks516
{
    internal static void Run(Action<string, bool> check, string folder)
    {
        Cache(check, folder);
        var options = new BlendOptions(Bars: 4);
        var mix = new Mix();
        for (int i = 0; i < 800; i++)
            mix.Clips.Add(new Clip { File = "beat.sid", Song = 1, Lane = i % 2, Length = 60,
                Start = i * 58, Out = 60, Bpm = 117 + i % 7, Tracks = [new(), new(), new(), new()] });
        Blend.All(mix, options with { Tempo = MixTempo.Median });
        for (int i = 0; i < 200; i++)
        {
            Clip host = mix.Clips[i * 4];
            var layer = new Clip { File = "sample.sid", Song = 1, Start = host.Start + 24, Lane = 2,
                Out = 2, Length = 60, Sample = new DjSample(host.Id, 1, 24, 26), Tracks = [new(), new(), new(), new()] };
            MixUpdate.MarkBuilt(layer);
            mix.Clips.Add(layer);
        }
        mix.Clips[55].Locked = mix.Clips[509].LockTransition = true;
        mix.Clips[703].Tempo.Add(30, 0.94);
        var expected = new Mix { Clips = [.. mix.Clips.Select(c => c.Copy())] };
        var warm = new Mix { Clips = [.. mix.Clips.Take(6).Select(c => c.Copy())] };
        Blend.ResetTempo(warm, warm.Clips, options);
        Reference(warm, options);
        using var cancel = new CancellationTokenSource();
        bool stopped = false;
        try { Blend.ResetGroup(warm, warm.Clips, options, cancel.Token, _ => cancel.Cancel()); }
        catch (OperationCanceledException) { stopped = true; }
        check("tempo sweep reports progress and honours cancellation", stopped);
        var watch = Stopwatch.StartNew();
        Reference(expected, options);
        double baseline = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        Blend.ResetTempo(mix, mix.Clips, options);
        double sweep = watch.Elapsed.TotalMilliseconds;
        Console.WriteLine($"Tempo reset 1000 clips 200 samples reference {baseline:F2} ms sweep {sweep:F2} ms speedup {baseline / sweep:F1}x");
        check("tempo sweep matches all curves, locks and sample positions of the 0.5.15 algorithm",
            mix.ToJson() == expected.ToJson() && mix.Clips.Count == 1000);
        // Coincident starts can split, merge or change order around locked tunes.
        var ties = new Mix { Clips = [.. mix.Clips.Take(15).Select(c => c.Copy())] };
        for (int i = 0; i < ties.Clips.Count; i++)
        {
            ties.Clips[i].Start = 25 * (i / 2);
            ties.Clips[i].Speed = i % 2 == 0 ? 0.6 : 1.8;
        }
        ties.Clips[8].LockTransition = true;
        expected = new Mix { Clips = [.. ties.Clips.Select(c => c.Copy())] };
        Reference(expected, options);
        Blend.ResetTempo(ties, ties.Clips, options);
        check("tempo sweep refreshes neighbours after crossings and ties", ties.ToJson() == expected.ToJson());
    }

    // Keep an independent reference for the old repeated-sort reset.
    private static void Reference(Mix mix, BlendOptions options)
    {
        var anchors = Blend.Protected(mix);
        List<Clip> Order() => [.. mix.Decks.OrderBy(c => c.Start)];
        var editable = Order().Where(c => mix.Clips.Contains(c) && !anchors.Contains(c)).ToList();
        foreach (Clip clip in editable)
        {
            double end = MixPlan.EndOf(clip);
            clip.Speed = 1;
            clip.SpeedByHand = clip.SpeedFromLeader = false;
            Blend.SetDrift(clip, 1);
            double moved = MixPlan.EndOf(clip) - end;
            foreach (Clip behind in Order().Where(c => c.Start > clip.Start).TakeWhile(c => !anchors.Contains(c)))
                behind.Start = Math.Max(clip.Start, behind.Start + moved);
        }
        foreach (Clip clip in editable) Blend.DrawEnds(mix, clip, options);
        DjMix.Follow(mix, options);
    }

    private static void Cache(Action<string, bool> check, string folder)
    {
        string path = Path.Combine(folder, "ratings-516");
        string stress = Path.Combine(folder, "ratings-517");
        using (var cold = new DjAuditionCache(stress, "benchmark"))
        {
            for (int i = 0; i < 1000; i++) cold.Measure($"case-{i}", () => i + 0.125, default);
            check("one open handle for a thousand cold auditions", cold.Opens == 1);
        }
        using (var hot = new DjAuditionCache(stress, "benchmark"))
        {
            bool correct = true;
            for (int i = 0; i < 1000; i++)
                correct &= hot.Measure($"case-{i}", () => i + 0.125, default) == i + 0.125;
            Console.WriteLine($"DJ restart 1000 trials · {hot.Statistics} · opens {hot.Opens}");
            check("1000 DJ scores survive a restart with at least 95 percent hits", correct && hot.Hits >= 950 && hot.Opens == 1);
            Parallel.For(1000, 10000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            {
                if (hot.Measure($"case-{i}", () => i + 0.125, default) != i + 0.125)
                    throw new InvalidDataException("Mismatched cache record");
            });
            check("10000 parallel and serial scores stay bounded with one handle", hot.Count <= 4096 && hot.Opens == 1);
            using var started = new ManualResetEventSlim();
            using var resume = new ManualResetEventSlim();
            using var abort = new CancellationTokenSource();
            var job = Task.Run(() => hot.Measure("during-clear", () =>
            {
                started.Set();
                if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
                return 0.73;
            }, default));
            try
            {
                if (!started.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
                abort.CancelAfter(10);
                bool cancelled = false;
                try { hot.Measure("during-clear", () => -1, abort.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                check("cancelling the parallel waiter leaves the owner running", cancelled && !job.IsCompleted);
                hot.Clear();
            }
            finally { resume.Set(); }
            check("a cleared generation cannot repopulate the cache after rendering",
                job.GetAwaiter().GetResult() == 0.73 && hot.Count == 0 && !File.Exists(Path.Combine(stress, "dj-scores.bin")));
        }
        using var first = new DjAuditionCache(path, "engine-1");
        var a = DjChecks515.Pulse("one.sid", "A");
        var b = DjChecks515.Pulse("two.sid", "B");
        string Key() => DjAuditionCache.Key(a, b, "a", "b", 0.4, 8);
        for (int i = 0; i < 50; i++)
        {
            a.Gain = 0.5 + i * 0.01;
            (a.Start, b.Start) = (i * 11.25, i * 11.25 + 6.12345);
            first.Measure(Key(), () => i + 0.125, default);
        }
        using var restart = new DjAuditionCache(path, "engine-1");
        bool valid = true;
        for (int i = 0; i < 50; i++)
        {
            double shift = 1234567.0 / Player.SampleRate;
            a.Gain = 0.5 + i * 0.01;
            a.Start = i * 11.25 + shift;
            b.Start = i * 11.25 + 6.12345 + shift;
            valid &= restart.Measure(Key(), () => i + 0.125, default) == i + 0.125;
        }
        Console.WriteLine($"DJ disk cache after restart and translation {restart.Hits}/50 hits");
        check("whole-frame shifts reuse at least 90 percent of persisted DJ scores", valid && restart.Hits >= 45);
        using var other = new DjAuditionCache(path, "engine-2");
        check("different rendering engines never share DJ ratings", other.Measure(Key(), () => 3, default) == 3 && other.Hits == 0);
        string previous = Key();
        a.Start += 0.25 / Player.SampleRate;
        b.Start += 0.25 / Player.SampleRate;
        check("a fractional frame changes the DJ audition signature", Key() != previous);
        first.Dispose();
        restart.Dispose();
        other.Dispose();
        File.WriteAllBytes(Path.Combine(path, "dj-scores.bin"), [1, 2]);
        using var damaged = new DjAuditionCache(path, "engine-1");
        check("a damaged DJ cache is safely repopulated", damaged.Measure(Key(), () => 1.2, default) == 1.2 && damaged.Hits == 0);
        damaged.Clear();
        check("clear removes disk and memory DJ scores", damaged.Measure(Key(), () => 0.2, default) == 0.2);
    }
}
