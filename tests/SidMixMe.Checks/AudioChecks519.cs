using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;

internal static class AudioChecks519
{
    internal static async Task Run(Action<string, bool> check, Mix original, IssueTarget target, StemService stems)
    {
        // Move the existing layered SID fixture away from zero so the first
        // window contains a full three seconds of non-aligned signal history.
        var mix = Mix.FromJson(original.ToJson());
        foreach (var clip in mix.Clips) clip.Start += 9.137;
        var scan = await MixExport.Inspect(mix, stems, null, default);
        var issue = scan.Report.Issues.First(i => i.Kind == MasterProblem.Limiter);
        var warning = AudioReview.For(scan, issue);
        string before = mix.ToJson();
        warning.Decide(mix, ReviewDecision.Intentional);
        var copy = Mix.FromJson(mix.ToJson());
        check("intentional audio warnings survive reopening and a variant copy",
            warning.Status(copy) == ReviewDecision.Intentional && warning.Status(copy.WorkingCopy()) == ReviewDecision.Intentional);
        copy.Clips[0].Title = "Renamed";
        var renamed = await MixExport.Inspect(copy, stems, null, default);
        check("a display name does not reopen a measured warning",
            AudioReview.For(renamed, issue).Status(copy) == ReviewDecision.Intentional);
        copy.Clips[0].Gain *= 0.9;
        var changed = await MixExport.Inspect(copy, stems, null, default);
        check("changed signal history reopens the same warning at the same time",
            AudioReview.For(changed, issue).Status(copy) == ReviewDecision.Pending);
        warning.Decide(mix, ReviewDecision.Checked);
        var sections = (warning with { Issue = issue with { Duration = 35 } }).Sections(60);
        check("guided audio includes all sections in bounded overlapping loops",
            warning.Status(mix) == ReviewDecision.Checked && sections.Length == 4 &&
            sections.All(s => s.To - s.From <= 12.00001) && sections[^1].To > issue.At + 35 &&
            sections.Zip(sections.Skip(1)).All(p => p.First.To >= p.Second.From));
        warning.Decide(mix, ReviewDecision.Pending);
        check("reopening the last audio decision removes optional project state", mix.ToJson() == before);
        var many = new Mix();
        warning.Decide(many, ReviewDecision.Intentional);
        for (int i = 0; i < 4096; i++)
            (warning with { Key = "extra-" + i }).Decide(many, ReviewDecision.Checked);
        check("long warning lists keep every deliberate decision",
            many.ReviewedAudio?.Count == 4097 && warning.Status(many) == ReviewDecision.Intentional);

        var clock = Stopwatch.StartNew();
        var reference = await scan.Test(mix, issue, target, stems, default, local: true, optimize: false);
        double initial = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var trial = await scan.Test(mix, issue, target, stems, default, local: true);
        double optimized = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var repeat = await scan.Test(mix, issue, target, stems, default, local: true);
        double cached = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine(FormattableString.Invariant(
            $"Gain search 519 · {trial.Attempts} trials · shared {trial.SharedFrames} frames · reference {initial:F1} ms · optimized {optimized:F1} ms · repeat {cached:F1} ms · saved {100 * (1 - optimized / initial):F1}%"));
        bool Same(MixInspection a, MixInspection b) => a.Report.Lufs == b.Report.Lufs &&
            a.Report.TruePeakDb == b.Report.TruePeakDb && a.Report.ReductionDb == b.Report.ReductionDb &&
            a.Report.Issues.SequenceEqual(b.Report.Issues) &&
            a.Capture(trial.Range, default).Captured!.SequenceEqual(b.Capture(trial.Range, default).Captured!);
        check("reused gain prefix matches every reference warning, selected step and stereo sample",
            trial.SharedFrames > 2.7 * Player.SampleRate && trial.Attempts > 1 &&
            trial.Attempts == reference.Attempts && trial.AdjustmentDb == reference.AdjustmentDb &&
            trial.Safe == reference.Safe && trial.Local && !trial.Cached && Same(reference.Proposal, trial.Proposal));
        check("repeat diagnosis returns a verified result with the same audition",
            repeat.Cached && Same(reference.Proposal, repeat.Proposal) && Same(reference.Muted, repeat.Muted));
        var adjusted = Mix.FromJson(before);
        adjusted.Gain *= 0.001;
        var other = await scan.Test(adjusted, issue, target, stems, default, local: true);
        check("changing master gain invalidates the remembered trial", !other.Cached && other.Before == 0);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var stopped = scan.Test(mix, issue, target, stems, cancel.Token, local: true);
        try { await stopped; } catch (OperationCanceledException) { }
        check("cancellation also applies to a cached trial", stopped.IsCanceled && mix.ToJson() == before);
    }
}
