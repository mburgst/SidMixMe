using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class BridgeRepairChecks
{
    internal static void Run(Action<string, bool> check)
    {
        PlanningChecks58.Run(check);
        Clip Tune(string title, double bpm, double lu = -18) => new()
        {
            Title = title, File = title + ".sid", Song = 1, Length = 120, Out = 120, Bpm = bpm, Key = "Am",
            Analysis = new TuneAnalysis(bpm, 0, "Am", 0) { Loudness = lu, Peak = 0.3, MusicEnd = 120, Confidence = 1 }
        };
        var first = Tune("First", 94);
        var last = Tune("Last", 120);
        var original = new Mix { Setlist = [first, last] };
        string before = original.ToJson();
        var options = new AutoMixOptions(Bars: 4, MaxTempoPercent: 10);
        var bridge = Tune("Bridge", 106);
        var match = BridgeFinder.Try(original.Setlist, 1, bridge, options, 0.75, default);
        var wrong = BridgeFinder.Try(original.Setlist, 1, Tune("Another", 94), options, 1, default);
        var loud = BridgeFinder.Try(original.Setlist, 1, Tune("Louder", 106, -6), options, 1, default);
        check("both sides of a 94 to 120 BPM bridge fit at 106 BPM",
            match.Into.Score > 60 && match.Out.Score > 60 && match.Score > wrong.Score && match.Score > loud.Score
            && Blend.Transitions(match.Plan).All(p => p.Kind == TransitionKind.Matched));
        check("bridge shortlist uses the second neighbour and key",
            BridgeFinder.Cost(first, new(106, "Am"), last, options) < BridgeFinder.Cost(first, new(94, "Am"), last, options)
            && BridgeFinder.Cost(first, new(106, "Am"), last, options) < BridgeFinder.Cost(first, new(106, "F#"), last, options));
        check("the private bridge audition honours gain and keeps the setlist unchanged",
            original.ToJson() == before && match.Plan.Gain == 0.75 && match.Plan.Clips[1].SourceId == bridge.Id);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool cancelled = false;
        try { BridgeFinder.Try(original.Setlist, 1, bridge, options, 1, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        check("bridge preparation is cancellable", cancelled);

        foreach (int count in new[] { 25, 50, 100, 250 })
        {
            var source = Enumerable.Range(0, count).Select(i => Tune($"Source {i}", 106 + i % 8)).ToArray();
            int gap = count / 2;
            var global = options with { MedianTempo = true, TargetSeconds = 72 * count, LevelVolumes = true };
            var input = source.ToList();
            input.Insert(gap, bridge);
            var full = new Mix { Clips = AutoMix.Build(input, global).Clips };
            var pairs = Blend.Transitions(full);
            var cache = BridgePlans.Prepare(null, source, gap, global, 1);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var fresh = cache.Evaluate(bridge, default);
            double firstMs = timer.Elapsed.TotalMilliseconds;
            var duplicate = bridge.Copy();
            duplicate.Id = Guid.NewGuid().ToString("N");
            timer.Restart();
            var reused = cache.Evaluate(duplicate, default);
            double cachedMs = timer.Elapsed.TotalMilliseconds;
            check($"{count} tunes: bridge matches both full-plan ratings with median and target, first {firstMs:F2} ms, cached {cachedMs:F2} ms",
                fresh.Into == AutoMix.Rate(pairs[gap - 1], global) && fresh.Out == AutoMix.Rate(pairs[gap], global)
                && ReferenceEquals(fresh, reused) && cache.Hits == 1
                && BridgePlans.Prepare(cache, source, gap, global, 1) == cache);
            if (count != 25) continue;
            duplicate.FirstBeat += 0.1;
            check("edited bridge grids invalidate scores", cache.Evaluate(duplicate, default) != fresh && cache.Hits == 1);
            check("the selected gap and mix settings invalidate the bridge plan",
                BridgePlans.Prepare(cache, source, gap - 1, global, 1) != cache &&
                BridgePlans.Prepare(cache, source, gap, global, 0.5) != cache &&
                BridgePlans.Prepare(cache, source, gap, options, 1) != cache);
            source[^1].Analysis = null;
            check("derived measurements invalidate the bridge plan", BridgePlans.Prepare(cache, source, gap, global, 1) != cache);
        }

        var root = Directory.CreateTempSubdirectory("sidmixme-repair-");
        try
        {
            string old = root.CreateSubdirectory("old").FullName, moved = root.CreateSubdirectory("new").FullName;
            string file = Path.Combine(old, "game.sid"), same = Path.Combine(moved, "game.sid");
            string other = Path.Combine(moved, "Renamed.SID"), path = Path.Combine(root.FullName, "test.sidmix");
            byte[] sid = MixChecks.Tune(true), changed = MixChecks.Tune(true, 26);
            sid[15] = changed[15] = 2;
            File.WriteAllBytes(file, sid);
            var project = new Mix
            {
                Setlist = [new Clip { File = file, Song = 1, Length = 30, Out = 30 }],
                Clips = [new Clip { File = file, Song = 2, Length = 30, Out = 26, In = 3 }]
            };
            MixFile.Save(path, project, null);
            var saved = MixFile.Load(path, null);
            check("own SIDs retain a content ID for every subtune",
                saved.Tunes.All(c => c.Md5 == MixFile.Md5Of(sid)) && ProjectRepair.Inspect(saved).Count == 0);
            File.Move(file, other);
            File.WriteAllBytes(same, changed);
            var issues = ProjectRepair.Inspect(saved);
            ProjectRepair.Search(issues, [moved]);
            check("renaming and same-name collisions use content across the timeline and setlist",
                issues is [{ Songs.Length: 2, Changed: false }] && issues[0].Selection?.File == other && issues[0].Choices.Count == 2);
            var pending = ProjectRepair.Prepare(issues, saved);
            check("repair has no side effects until accepted", saved.Tunes.All(c => c.File == file));
            pending();
            check("repair preserves song numbers and trims", saved.Tunes.All(c => c.File == other)
                && saved.Setlist[0].Song == 1 && saved.Clips[0] is { Song: 2, In: 3, Out: 26 });
            File.WriteAllBytes(file, changed);
            var replaced = MixFile.Load(path, null);
            issues = ProjectRepair.Inspect(replaced);
            check("a changed file requires manual acceptance", issues is [{ Changed: true, Selection: null }]);
            MixFile.Save(path, replaced, null);
            check("saving unrelated edits cannot accept the new file", ProjectRepair.Inspect(MixFile.Load(path, null)).Count == 1);
            var issue = issues.Single();
            issue.Selection = issue.Choices.Single();
            File.WriteAllBytes(file, sid);
            bool stale = false;
            try { ProjectRepair.Prepare(issues, replaced)(); }
            catch (InvalidDataException) { stale = true; }
            check("repair refuses a candidate changed after preview", stale && replaced.Clips[0].Md5 == MixFile.Md5Of(sid));
            replaced.Clips[0].GridByHand = true;
            replaced.Clips[0].Bpm = replaced.Setlist[0].Bpm = 115;
            issue.Selection = RepairCandidate.Read(same);
            ProjectRepair.Prepare(issues, replaced)();
            check("confirmed replacements refresh measured facts but retain a hand-edited grid",
                replaced.Clips[0].Bpm == 115 && replaced.Setlist[0].Bpm is null &&
                replaced.Tunes.All(c => c.Md5 == MixFile.Md5Of(changed) && c.File == same));
            var legacy = new SourceProblem(file, null, [1], false);
            var nested = new SourceProblem(Path.Combine(old, "sub", "next.sid"), null, [2], false);
            Directory.CreateDirectory(Path.Combine(moved, "sub"));
            File.WriteAllBytes(Path.Combine(moved, "sub", "next.sid"), sid);
            ProjectRepair.Search([legacy], [moved]);
            check("a legacy filename alone remains a suggestion", legacy.Selection == null && legacy.Choices.Count == 1);
            check("folder mapping carries relative paths and validates songs",
                ProjectRepair.MapFolder([legacy, nested], old, moved, default) == 2 && legacy.Selection?.File == same &&
                nested.Selection?.File == Path.Combine(moved, "sub", "next.sid") &&
                !nested.Accepts(new(same, "other", new SidFile("", "", "", 1, 1, 1))));
            bool stopped = false;
            try { ProjectRepair.Search([legacy], [moved], null, cts.Token); }
            catch (OperationCanceledException) { stopped = true; }
            check("a folder search honours cancellation", stopped);
        }
        finally { root.Delete(true); }
    }
}
