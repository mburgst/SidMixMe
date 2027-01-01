using SidMixMe.Audio;
using SidMixMe.Mixing;

internal static class MonitorChecks516
{
    internal static async Task Run(Action<string, bool> check, Mix mix, StemService stems, string output)
    {
        Stereo(check);
        // Keep the original EQ and echo. Only the added sample should drive
        // the limiter on this transition.
        var context = new Mix { Clips = [.. mix.Clips.Select(c => c.Copy())], Gain = 16 };
        foreach (var clip in context.Clips) clip.Gain = 0.02;
        var range = new MixRange(2.5061, 3.7281);
        var pair = await MixExport.Inspect(context, stems, null, default, range);
        var host = context.Clips[0];
        var layer = new Clip
        {
            File = host.File, Song = host.Song, Title = "Insert", Lane = 2,
            Start = 2.85, Length = host.Length, Out = 0.52, Gain = 10,
            Sample = new DjSample(host.Id, 1, 0.4, 0.92)
        };
        layer.Volume.Add(0.1, 1);
        context.Clips.Add(layer);
        var result = await MixExport.Inspect(context, stems, null, default, range);
        check("a third-lane insert reveals a limiter issue absent from the isolated pair",
            pair.Report.ReductionDb < 3 && result.Report.Issues.Any(i =>
                i.Message.StartsWith("Limiter") && i.At >= 2.70 && i.At < 3.4) &&
            result.Plan.Clips[0].Tracks[0].Settings.Volume.At(0.5) < 1e-6 &&
            result.Context(3.21).Contains("Insert (sample)") && result.Context(3.21).Contains("(echo)"));

        var limiter = result.Report.Issues.First(i => i.Kind == MasterProblem.Limiter);
        var target = result.Targets(context, limiter).FirstOrDefault(t => t.ClipId == layer.Id && t.Track == -1);
        check("the warning points to the sample and offers its SID voices", target != null &&
            result.Targets(context, limiter).Any(t => t.ClipId == layer.Id && t.Track == 0));
        if (target != null)
        {
            string snapshot = context.ToJson();
            var test = await result.Test(context, limiter, target, stems, default);
            check("muting the sample removes its limiter event and preview leaves the document alone",
                test.Before > 0 && test.Without == 0 && test.Improved && context.ToJson() == snapshot);
            var revised = Mix.FromJson(snapshot);
            if (test.CanApply(revised)) test.Apply(revised);
            var heard = await MixExport.Inspect(revised, stems, null, default, test.Range);
            check("the proposed level previews the exact settings subsequently applied",
                revised.Clips[^1].Gain < layer.Gain &&
                test.Proposal.Capture(test.Range, default).Captured!.SequenceEqual(heard.Capture(test.Range, default).Captured!));
            revised.Clips[^1].Locked = true;
            check("locked inserts refuse level corrections", !test.CanApply(revised));
        }
        CheckReuse(check, pair.Plan, stems);

        await MixExport.ToFile(context, stems, output, null, default);
        var whole = FileChecks.ReadWav(output);
        var slice = result.Capture(range, default);
        var captured = slice.Captured!;
        int first = (int)slice.Range.Start * 2;
        bool identical = true;
        for (int k = 0; k < captured.Length; k++)
            identical &= whole[first + k] == (int)Math.Clamp(MathF.Round(captured[k] * 8388608), -8388608, 8388607);
        check("the transition inspection preserves full-export PCM with EQ, echo, ducking, gain and limiting",
            identical && captured.Length == (slice.Range.End - slice.Range.Start) * 2);
    }

    private static void CheckReuse(Action<string, bool> check, MixPlan pair, StemService stems)
    {
        // Several edits to the final two clips of a 100-clip mix. Use the
        // actual renderer, master meter, limiter and the exact same SID audio
        // throughout. No disk-level shortcuts in the two measured passes.
        var main = pair.Clips[0];
        var mix = new Mix { Gain = 1.125 };
        for (int i = 0; i < 100; i++)
        {
            var c = main.Clip.Copy();
            c.Id = "scan-" + i;
            c.Start = i * 0.30;
            c.Gain = 0.8;
            c.Out = c.In + 0.45;
            mix.Clips.Add(c);
        }
        var sources = new Dictionary<string, string> { [main.Clip.File] = "test-audio-517" };
        MixPlan Make() => MixPlan.Create(mix, _ => new ClipSound(main.Sound, true, true, 1, null));
        var first = Make();
        MasterCheck.Measure(first, null, default, null, new ExportReuse(stems, first, sources));
        mix.Clips[^2].Bass.Gain = 1.3;
        mix.Clips[^1].Gain = 0.35;
        var updated = Make();
        var reuse = new ExportReuse(stems, updated, sources);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var full = MasterCheck.Measure(updated, null, default);
        var all = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var actual = MasterCheck.Measure(updated, null, default, null, reuse);
        var elapsed = timer.Elapsed.TotalMilliseconds;
        double fraction = reuse.ReusedFrames / (updated.Length * Player.SampleRate);
        Console.WriteLine($"Selective master review 100 clips skipped {fraction:P1} frames · full {all:F1} ms · edited {elapsed:F1} ms");
        check("a local EQ and gain edit skips at least 70% of the full master render with identical results",
            fraction >= 0.70 && actual.Lufs == full.Lufs && actual.TruePeakDb == full.TruePeakDb &&
            actual.ReductionDb == full.ReductionDb && actual.Issues.SequenceEqual(full.Issues));
        mix.Clips[0].Gain *= 0.75;
        var changed = Make();
        var fresh = new ExportReuse(stems, changed, sources);
        var renderer = new MixRenderer(Player.SampleRate);
        var meter = new MasterCheck();
        check("no master history survives changing the first audible source",
            fresh.ResumeScan((long)(updated.Length * Player.SampleRate), ref renderer, ref meter) == 0);
    }

    private static void Stereo(Action<string, bool> check)
    {
        const int rate = Player.SampleRate;
        float[] Signal(bool flip)
        {
            var samples = new float[2 * rate];
            for (int i = 0; i < rate; i++)
            {
                float bass = (float)(0.25 * Math.Sin(Math.Tau * 80 * i / rate));
                samples[2 * i] = bass;
                samples[2 * i + 1] = flip && i >= rate / 4 ? -bass : bass;
            }
            return samples;
        }
        MasterReport Check(float[] input)
        {
            var meter = new MasterCheck();
            for (int i = 0; i < input.Length; i += 512)
                meter.Add(input.AsSpan(i, Math.Min(input.Length - i, 512)), 1);
            return meter.Finish();
        }
        var mono = Signal(false);
        var stereo = Signal(true);
        var report = Check(stereo);
        check("centred bass is safe and inverted bass is located within 50 ms across uneven blocks",
            Check(mono).Issues.Count == 0 && report.Issues.Any(i => i.Message.StartsWith("Phase") && Math.Abs(i.At - 0.25) < 0.05)
            && report.Issues.Any(i => i.Message.StartsWith("Bass cancellation") && Math.Abs(i.At - 0.25) < 0.05));
        check("a phase warning spans the measured interval and records its strongest loss",
            report.Issues.Any(i => i.Kind == MasterProblem.Phase && Math.Abs(i.Duration - 0.75) < 0.05 && i.Magnitude >= 60));
        var pan = Signal(false);
        for (int i = 1; i < pan.Length; i += 2) pan[i] = 0;
        check("panning one signal alone does not trigger a mono loss warning",
            !Check(pan).Issues.Any(i => i.Kind is MasterProblem.Phase or MasterProblem.BassPhase));
        Player.FoldMono(stereo);
        check("mono audition preserves centred levels and cancels opposite channels",
            mono.AsSpan(0, rate / 2).SequenceEqual(stereo.AsSpan(0, rate / 2)) && stereo.Skip(rate / 2).All(n => n == 0));
        var pulse = new float[2 * rate];
        pulse[511] = 0.95f;
        var findings = Check(pulse).Issues;
        check("a right-channel impulse at the block edge gives independent peak and click warnings",
            findings.Any(i => i.Message.Contains("peak · right")) &&
            findings.Any(i => i.Message.Contains("click · right") && Math.Abs(i.At - 255d / rate) < 1d / rate));
    }
}
