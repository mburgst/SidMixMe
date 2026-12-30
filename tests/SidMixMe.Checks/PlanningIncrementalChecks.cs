using System.Diagnostics;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class PlanningIncrementalChecks
{
    internal static void Run(Action<string, bool> check)
    {
        Clip[] set = [.. Enumerable.Range(0, 12).Select(i => new Clip
        {
            File = $"Plan{i}.sid", Song = 1, Length = 140 + i, Out = 140 + i, Bpm = 112 + i,
            FirstBeat = 0.123, Key = "Am", Tracks = [new(), new(), new(), new()],
            Analysis = new TuneAnalysis(112 + i, 0.123, "Am", 0)
                { Confidence = 1, MusicEnd = 140 + i, Loudness = -20 - i, Peak = 0.5 }
        })];
        var options = new AutoMixOptions(Bars: 4, SmartTransitions: true, LevelVolumes: true);
        var cache = new Blend.PlanCache();

        static string Normalized(List<Clip> clips)
        {
            // The automatic-edit stamp includes the generated instance ID.
            // Verify it before normalizing, then recalculate only that stamp.
            foreach (Clip clip in clips)
            {
                clip.Id = clip.SourceId!;
                MixUpdate.MarkBuilt(clip);
            }
            return new Mix { Clips = clips }.ToJson();
        }

        bool Same(AutoMixOptions settings, out int hits)
        {
            var full = AutoMix.Plan(set, settings, null, 8, default, null);
            int before = cache.Hits;
            var fast = AutoMix.Plan(set, settings, null, 8, default, cache);
            hits = cache.Hits - before;
            return full.Blended == fast.Blended && full.Clips.Zip(fast.Clips).All(p =>
                p.First.Id != p.Second.Id && MixUpdate.StillAutomatic(p.First) && MixUpdate.StillAutomatic(p.Second))
                && Normalized(full.Clips) == Normalized(fast.Clips);
        }

        var first = AutoMix.Plan(set, options, null, 8, default, cache);
        first.Clips[1].Volume.Add(6, 0);
        first.Clips[2].FadeIn?.Tempo?.Was.Clear();
        check("incremental fades are detached from previous results and retain fresh clip IDs",
            Same(options, out int hits) && hits == set.Length - 1);

        set[2].MaxSeconds = 61;
        set[2].Analysis = set[2].Analysis! with { Loudness = -35, Peak = 0.94 };
        check("shortening one tune reuses distant fades with exact new starts and global levelling",
            Same(options, out hits) && hits >= 5 && hits < set.Length - 1);

        set[5].Bpm = 84;
        set[5].TempoLimit = 6;
        set[6].ProtectTempo = true;
        set[7].GridAnchors = [new(10, 124)];
        set[8].HotCues = [new(1, 8, "Intro", 1, HotCueKind.MixIn)];
        set[9].Tempo.Add(30, 1.1);
        set[10].Bpm = null;
        check("local grids, protection, limits, hot cues, curves and missing beats invalidate affected fades",
            Same(options, out hits) && hits < set.Length - 1);

        (set[3], set[4]) = (set[4], set[3]);
        set[8].HotCues![0] = new(1, 16, "Intro", 1, HotCueKind.MixIn);
        check("changing order and editing a cue in place produce the same plan as a fresh build",
            Same(options, out hits) && hits > 0 && hits < set.Length - 1);

        var global = options with { MedianTempo = true, SmartTransitions = false, MaxTempoPercent = 10 };
        check("switching global transition policy drops incompatible cached fades", Same(global, out hits) && hits == 0);
        set[0].Bpm = 170;
        check("a changed median recomputes dependent speeds", Same(global, out _));

        var target = options with { TargetSeconds = 845 };
        check("duration trials reuse matching phrase lengths without changing the best result", Same(target, out hits) && hits > 0);
        var expected = AutoMix.Estimate(set, target, default, null);
        var estimate = AutoMix.Estimate(set, target, default, cache);
        check("incremental estimates preserve all transition ratings and heard duration",
            expected.Seconds == estimate.Seconds && expected.Transitions.SequenceEqual(estimate.Transitions));

        set[7].LockTransition = true;
        check("a locked pair takes the conservative full planning path", Same(options, out hits) && hits == 0);

        var many = Enumerable.Range(0, 100).Select(i =>
        {
            var c = set[i % 3].Copy();
            c.Id = Guid.NewGuid().ToString("N");
            return c;
        }).ToArray();
        _ = AutoMix.Estimate(many, options, default, cache);
        many[49].MaxSeconds = 43;
        int previous = cache.Hits;
        var watch = Stopwatch.StartNew();
        var fresh = AutoMix.Estimate(many, options, default, null);
        double cold = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var warm = AutoMix.Estimate(many, options, default, cache);
        double elapsed = watch.Elapsed.TotalMilliseconds;
        int reused = cache.Hits - previous;
        check("editing one slot in a 100-tune list preserves the estimate and reuses distant transitions",
            reused >= 90 && fresh.Seconds == warm.Seconds && fresh.Transitions.SequenceEqual(warm.Transitions));
        Console.WriteLine($"100 tunes, {reused}/99 fades reused, full {cold:F1} ms, incremental {elapsed:F1} ms");
    }
}
