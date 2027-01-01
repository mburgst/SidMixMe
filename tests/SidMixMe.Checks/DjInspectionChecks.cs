using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class DjInspectionChecks
{
    internal static async Task Run(Action<string, bool> check, List<DjAlternative> choices, StemService stems)
    {
        // Exercise an active filter and echo across the split. Use genuine
        // alternative cues and a separate layer inside each candidate mix.
        var intro = choices[0].Left.Copy();
        intro.Id = "intro";
        intro.Start = 0;
        intro.In = 0;
        intro.Out = 30;
        intro.Filter = 0.3;
        intro.FadeOut = new(25, 30, Echo: true);
        var passages = choices.Select((choice, index) =>
        {
            Clip a = choice.Left.Copy(), b = choice.Right.Copy();
            a.Start += 29;
            b.Start += 29;
            var insert = new Clip
            {
                Id = "insert", File = b.File, Song = b.Song, Length = b.Length, Out = 1.5,
                Start = b.Start + 0.5, Gain = 1 + index, Lane = 2,
                Sample = new DjSample(b.Id, 1, 0, 1.5)
            };
            var mix = new Mix { Clips = [intro.Copy(), a, b, insert], Gain = 1.5 };
            return new MixExport.Passage(mix, new(b.Start - 0.7, b.Start + 3));
        }).ToArray();
        var timer = Stopwatch.StartNew();
        var quick = MixExport.ListenEarly(passages[1], stems, default);
        List<int> order = [];
        double first = -1;
        var reports = await MixExport.InspectTogether(passages, stems, null, default, (i, _) =>
        {
            if (order.Count == 0) first = timer.Elapsed.TotalMilliseconds;
            order.Add(i);
        }, 1);
        double shared = timer.Elapsed.TotalMilliseconds;
        var cue = await quick;
        check("the selected cue is playable and exact results arrive in priority order",
            cue.Captured is { Length: > 0 } samples && samples.Any(x => x != 0) &&
            first >= 0 && first <= shared && order.SequenceEqual(new[] { 1, 0, 2 }));
        bool identical = true, audible = false;
        for (int i = 0; i < passages.Length; i++)
        {
            // Compare with a fresh, uninterrupted full export pass over
            // the same arrangement. Never use a checkpoint as the oracle.
            var passage = passages[i];
            var sounds = await stems.FinalSounds(passage.Mix.Clips, null, default);
            var expected = MixPlan.FromSounds(passage.Mix, sounds);
            var result = reports[i];
            var slice = result.Capture(passage.Range, default);
            var output = slice.Captured!;
            var renderer = new MixRenderer(Player.SampleRate);
            var block = new float[ExportWindow.Block * 2];
            int pos = 0;
            for (long at = 0; at < slice.Range.End; at += ExportWindow.Block)
            {
                renderer.Render(expected, at, block);
                int start = (int)Math.Clamp(slice.Range.Start - at, 0, ExportWindow.Block) * 2;
                int count = Math.Min(block.Length - start, output.Length - pos);
                identical &= block.AsSpan(start, count).SequenceEqual(output.AsSpan(pos, count));
                pos += count;
            }
            identical &= pos == output.Length;
            audible |= output.Any(x => x != 0);
            var report = MasterCheck.Measure(expected, null, default, passage.Range);
            identical &= report.Lufs == result.Report.Lufs && report.TruePeakDb == result.Report.TruePeakDb &&
                report.ReductionDb == result.Report.ReductionDb && report.Issues.SequenceEqual(result.Report.Issues);
        }
        check("all three DJ drafts have full-export PCM, warning times and levels across a shared checkpoint", identical && audible);
        Console.WriteLine($"DJ context {reports.Length} alternatives combined {shared:F1} ms, PCM exact {identical}");
        using var step = new CancellationTokenSource();
        int received = 0;
        bool interrupted = false;
        try
        {
            await MixExport.InspectTogether(passages, stems, null, step.Token,
                (_, _) => { received++; step.Cancel(); }, 2);
        }
        catch (OperationCanceledException) when (step.IsCancellationRequested) { interrupted = true; }
        check("closing after one streamed take cancels later results", interrupted && received == 1);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        bool stopped = false;
        try { await MixExport.InspectTogether(passages, stems, null, cancel.Token); }
        catch (OperationCanceledException) { stopped = true; }
        check("cancelling the shared inspection releases the batch", stopped);
        await Restart(check, stems, intro.File);
    }

    private static bool Same(MasterReport a, MasterReport b) =>
        a.Lufs == b.Lufs && a.TruePeakDb == b.TruePeakDb && a.ReductionDb == b.ReductionDb &&
        a.Issues.SequenceEqual(b.Issues);

    private static async Task Restart(Action<string, bool> check, StemService stems, string file)
    {
        // The earlier insert is silent by the periodic checkpoint. It
        // still determines the host's ducking curve, so keep that source.
        var host = new Clip { File = file, Song = 1, Start = 21, Length = 9, Out = 9, Filter = 0.3 };
        var end = new Clip { File = file, Song = 1, Start = 26.5, Length = 3, Out = 3 };
        var finished = new Clip { File = file, Song = 1, Length = 3, Out = 2 };
        var insert = new Clip { File = file, Song = 1, Start = 22, Length = 3, Out = 1, Lane = 2,
            Sample = new(host.Id, 1, 1, 2) };
        var range = new MixRange(27, 29);
        var takes = Enumerable.Range(0, 2).Select(i =>
        {
            var mix = new Mix { Gain = 1.05193, Clips = [finished.Copy(), host.Copy(), insert.Copy(), end.Copy()] };
            mix.Clips[^1].Gain = 0.55 + i * 0.2;
            return new MixExport.Passage(mix, range);
        }).ToArray();
        const long interval = 256L * ExportWindow.Block;
        string[] Points() => Directory.Exists(MixerPointCache.Folder)
            ? Directory.GetFiles(MixerPointCache.Folder, $"{interval:X16}-*.mixpt") : [];
        var existing = Points();
        using var cancel = new CancellationTokenSource();
        bool stopped = false;
        try
        {
            await MixExport.InspectTogether(takes, stems, (stage, progress) =>
            {
                if (stage == "Preparing common audio" && progress >= 0.56) cancel.Cancel();
            }, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { stopped = true; }
        var source = takes[0].Mix;
        Dictionary<string, string> identities = [];
        var sounds = await stems.FinalSounds(source.Clips, null, default, ids => identities = ids);
        long start = ExportWindow.Of(AutoMix.Duration(source.Clips), range).Start;
        long Pin()
        {
            using var fresh = new StemService(C64Roms.None, Player.SampleRate);
            return new ExportReuse(fresh, source.Gain,
                [.. source.Clips.Index().Select(p => (p.Item, sounds[p.Index].ArrangedKey))], identities).Pin(start);
        }
        check("cancelling a DJ comparison preserves the last completed interval on disk", stopped && Pin() == interval);
        source.Clips[0].Gain *= 0.5;
        check("an earlier gain edit invalidates the cancelled DJ comparison", Pin() == 0);
        source.Clips[0].Gain *= 2;
        // Damage just the point produced by this fixture.
        bool rejected = false;
        if (Points().Except(existing).ToArray() is [var point])
        {
            var data = File.ReadAllBytes(point);
            data[0] ^= 1;
            try
            {
                File.WriteAllBytes(point, data);
                rejected = Pin() == 0;
            }
            finally
            {
                data[0] ^= 1;
                File.WriteAllBytes(point, data);
            }
        }
        check("a damaged DJ checkpoint is rejected", rejected && Pin() == interval);
        using var restart = new StemService(C64Roms.None, Player.SampleRate);
        var actual = await MixExport.InspectTogether(takes, restart, null, default);
        check("a restarted DJ check drops finished decks but preserves old ducking routes",
            actual.All(a => a.Plan.Clips.Length == 3 && a.Plan.Clips.Any(c => c.Clip.Id == insert.Id) &&
                a.Plan.Clips.All(c => c.Clip.Id != finished.Id)));
        ExportReuse.Clear(restart, levels: false);
        bool exact = true;
        foreach (var (i, take) in takes.Index())
        {
            var plan = MixPlan.FromSounds(take.Mix, sounds);
            var report = MasterCheck.Measure(plan, null, default, range);
            // Use an uninterrupted renderer as the reference. The playback
            // result must still work when its on-disk checkpoint is gone.
            var window = ExportWindow.Of(plan.Length, range);
            var renderer = new MixRenderer(Player.SampleRate);
            var buffer = new float[ExportWindow.Block * 2];
            var pcm = actual[i].Capture(range, default).Captured!;
            int position = 0;
            for (long at = 0; at < window.End; at += ExportWindow.Block)
            {
                var span = window.Read(plan, renderer, buffer, at);
                exact &= span.SequenceEqual(pcm.AsSpan(position, span.Length));
                position += span.Length;
            }
            exact &= position == pcm.Length && pcm.Any(value => value != 0) && Same(report, actual[i].Report);
        }
        check("cancel, restart and cache eviction preserve full DJ samples, meters and warnings", exact);
    }

    // Only the optional benchmark runs three independent full lead-ins.
    // The clips use the same verified stems on both paths. A different
    // master gain excludes all checkpoints from the preceding range test.
    internal static async Task<bool> Hour(Mix hour, StemService stems)
    {
        const double entry = 59 * 60;
        var variants = Enumerable.Range(0, 3).Select(i =>
        {
            var mix = new Mix { Clips = [.. hour.Clips.Select(c => c.Copy())], Gain = 7.5 };
            mix.Clips[58].Filter = 0.1 * (i + 1);
            mix.Clips[59].Bass.Gain = 0.6 + i * 0.2;
            return new MixExport.Passage(mix, new(entry - 3, entry + 9));
        }).ToArray();
        await stems.FinalSounds(variants[0].Mix.Clips, null, default);
        var watch = Stopwatch.StartNew();
        var baseline = new List<MasterReport>();
        foreach (var item in variants)
        {
            var sounds = await stems.FinalSounds(item.Mix.Clips, null, default);
            var plan = MixPlan.FromSounds(item.Mix, sounds);
            baseline.Add(MasterCheck.Measure(plan, null, default, item.Range));
        }
        double separate = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        double firstReport = -1;
        var early = MixExport.ListenEarly(variants[0] with { Range = new(entry - 2, entry + 3) }, stems, default);
        var batch = MixExport.InspectTogether(variants, stems, null, default,
            (index, _) => { if (index == 0) firstReport = watch.Elapsed.TotalMilliseconds; });
        var cue = await early;
        double playable = watch.Elapsed.TotalMilliseconds;
        var shared = await batch;
        double together = watch.Elapsed.TotalMilliseconds;
        bool same = shared.Length == baseline.Count && shared.Zip(baseline).All(pair => Same(pair.First.Report, pair.Second));
        Console.WriteLine($"DJ context 60 min, 3 variants, independent cold scans {separate:F1} ms, batch {together:F1} ms, speedup {separate / together:F2}x, identical {same}");
        Console.WriteLine($"DJ context 60 min, quick cue {playable:F1} ms, first exact report {firstReport:F1} ms, all {together:F1} ms, quick cue saving {100 * (1 - playable / together):F1}%");
        // Drop meter reports to force a fresh measurement rather than a
        // cached result. A new stem service must verify the persisted DSP
        // state itself. Keep machine-dependent timings diagnostic only.
        var pcm = shared.Select((item, i) => item.Capture(variants[i].Range, default).Captured!).ToArray();
        MasterReportCache.Clear();
        using var restart = new StemService(C64Roms.None, Player.SampleRate);
        double ready = -1;
        watch.Restart();
        var resumed = await MixExport.InspectTogether(variants, restart, null, default,
            (index, _) => { if (index == 0) ready = watch.Elapsed.TotalMilliseconds; });
        double all = watch.Elapsed.TotalMilliseconds;
        int prepared = resumed.Max(t => t.Plan.Clips.Length);
        bool exact = resumed.Index().All(p => Same(p.Item.Report, baseline[p.Index]) &&
            p.Item.Capture(variants[p.Index].Range, default).Captured!.AsSpan().SequenceEqual(pcm[p.Index]));
        Console.WriteLine($"DJ context 60 min after restart, first exact report {ready:F1} ms, all {all:F1} ms, prepared at most {prepared} clips, PCM and warnings exact {exact}");
        return same && firstReport > 0 && cue.Captured is { Length: 5 * Player.SampleRate * 2 } &&
            ready > 0 && prepared is > 0 and < 10 && exact;
    }
}
