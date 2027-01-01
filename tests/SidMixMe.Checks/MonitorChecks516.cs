using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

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
        // The echoing clip ends at 3.2 s. The second and third taps are
        // still sounding here. A cut at the warning time itself does nothing.
        var tail = new MasterIssue(3.65, "Echo probe") { Kind = MasterProblem.Limiter, Duration = 0.06 };
        var echo = pair.Targets(context, tail).Single(t => t.ClipId == context.Clips[1].Id && t.Track == -1);
        var echoTrial = await pair.Test(context, tail, echo, stems, default, local: true);
        var direct = await pair.Test(context, tail, echo, stems, default, local: true, optimize: false);
        var listen = new MixRange(3.65, 3.71);
        var adjusted = echoTrial.Proposal.Capture(listen, default).Captured!;
        check("local echo correction reaches the audible tail without changing whole-clip gain",
            echoTrial.EchoSource && echoTrial.Local && echoTrial.Cut is { Start: < 2.45, End: > 2.86 } &&
            echoTrial.Proposal.Plan.Clips[1].Clip.Gain == context.Clips[1].Gain &&
            !adjusted.SequenceEqual(echoTrial.Original.Capture(listen, default).Captured!) &&
            adjusted.SequenceEqual(direct.Proposal.Capture(listen, default).Captured!) &&
            echoTrial.Proposal.Report.Lufs == direct.Proposal.Report.Lufs &&
            echoTrial.Proposal.Report.TruePeakDb == direct.Proposal.Report.TruePeakDb);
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
            await AudioChecks519.Run(check, context, target, stems);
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

            // Keep the overloaded fixture for the whole-clip trial above. A
            // moderate overload also exercises the smallest complete fix.
            var moderate = Mix.FromJson(snapshot);
            moderate.Clips[^1].Gain *= Math.Pow(10, (7 - test.Before) / 20);
            var moderateScan = await MixExport.Inspect(moderate, stems, null, default);
            var eventToFix = moderateScan.Report.Issues.First(i => i.Kind == MasterProblem.Limiter);
            string beforePatch = moderate.ToJson();
            var patch = await moderateScan.Test(moderate, eventToFix, target, stems, default, local: true);
            Console.WriteLine($"Local gain search {patch.Attempts} trials · {patch.AdjustmentDb} dB · reduction {patch.Before:F1} → {patch.After:F1}");
            check("local diagnosis chooses a safe half-dB step and leaves the input unchanged",
                patch.Local && patch.CanApply(moderate) && patch.AdjustmentDb < 0 && patch.AdjustmentDb * 2 % 1 == 0 &&
                patch.After == 0 && patch.Attempts == -2 * patch.AdjustmentDb && moderate.ToJson() == beforePatch);
            if (patch.CanApply(moderate))
            {
                var copy = Mix.FromJson(beforePatch);
                patch.Apply(copy);
                copy = Mix.FromJson(copy.ToJson());
                var insert = copy.Clips[^1];
                var updated = await MixExport.Inspect(copy, stems, null, default, patch.Range);
                check("local ramp survives save/reload and preserves automation, ducking and the exact audition",
                    insert.LevelCuts is { Length: 1 } && insert.Gain == moderate.Clips[^1].Gain && insert.Volume.Points.SequenceEqual(layer.Volume.Points) &&
                    updated.Plan.Clips[0].Tracks[0].Settings.Volume.Points.SequenceEqual(
                        moderateScan.Plan.Clips[0].Tracks[0].Settings.Volume.Points) &&
                    patch.Proposal.Capture(patch.Range, default).Captured!.SequenceEqual(updated.Capture(patch.Range, default).Captured!));
                if (patch.After == 0 && patch.AdjustmentDb < -0.5)
                {
                    var previous = Mix.FromJson(beforePatch);
                    target.Change(previous, Math.Pow(10, (patch.AdjustmentDb + 0.5) / 20), patch.Cut);
                    var prior = await MixExport.Inspect(previous, stems, null, default, patch.Range);
                    check("the next smaller level correction still limits or creates a new problem",
                        prior.Report.Issues.Any(i => i.Kind == MasterProblem.Limiter) ||
                        !MixInspection.NoNewWarnings(patch.Original.Report, prior.Report));
                }
            }
            var extended = patch with { Range = new(0, 40.1) };
            check("a long diagnosis offers bounded loops through the last second of its warning",
                extended.Audition(0).To == 12 && extended.Audition(extended.Segments - 1).To == 40.1);
            var newPeak = new MasterIssue(0.2, "New click") { Kind = MasterProblem.Click };
            check("a new neighbouring issue blocks a proposed cut", !MixInspection.NoNewWarnings(patch.Original.Report,
                patch.Original.Report with { Issues = [.. patch.Original.Report.Issues, newPeak] }));
            var testVoice = host.Copy();
            testVoice.LevelCuts = [new(0, 0.1, 0.2, 0.6, 0.7, 0.5)];
            check("a voice cut is smooth, bounded and keeps other voices at the same level",
                testVoice.CutFactor(0, 0) == 1 && testVoice.CutFactor(0, 0.15) is > 0.74 and < 0.76 &&
                testVoice.CutFactor(0, 0.3) == 0.5 && testVoice.CutFactor(0, 0.65) is > 0.74 and < 0.76 &&
                testVoice.CutFactor(0, 0.8) == 1 && testVoice.CutFactor(1, 0.3) == 1);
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
        MixerPointCache.Clear(scansOnly: true);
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
        // The disk must still contain the original arrangement at restart.
        // Otherwise the last checkpoint could already include both edits.
        var actual = MasterCheck.Measure(updated, null, default, null, reuse, store: false);
        var elapsed = timer.Elapsed.TotalMilliseconds;
        double fraction = reuse.ReusedFrames / (updated.Length * Player.SampleRate);
        Console.WriteLine($"Selective master review 100 clips skipped {fraction:P1} frames · full {all:F1} ms · edited {elapsed:F1} ms");
        check("a local EQ and gain edit skips at least 70% of the full master render with identical results",
            fraction >= 0.70 && actual.Lufs == full.Lufs && actual.TruePeakDb == full.TruePeakDb &&
            actual.ReductionDb == full.ReductionDb && actual.Issues.SequenceEqual(full.Issues));
        using var restarted = new StemService(C64Roms.None, Player.SampleRate);
        var disk = new ExportReuse(restarted, updated, sources);
        timer.Restart();
        var resumed = MasterCheck.Measure(updated, null, default, null, disk);
        double afterRestart = disk.ReusedFrames / (updated.Length * Player.SampleRate);
        Console.WriteLine($"Master restart 100 clips skipped {afterRestart:P1} frames · {timer.Elapsed.TotalMilliseconds:F1} ms");
        check("a new service restores at least 90% of a late edit with exactly the same metering and warnings",
            afterRestart >= 0.90 && resumed.Lufs == full.Lufs && resumed.TruePeakDb == full.TruePeakDb &&
            resumed.ReductionDb == full.ReductionDb && resumed.Issues.SequenceEqual(full.Issues));
        var changedSource = new Dictionary<string, string> { [main.Clip.File] = "different-bytes" };
        var switched = new ExportReuse(restarted, updated, changedSource);
        var position = new MixRenderer(Player.SampleRate);
        var detector = new MasterCheck();
        check("a changed SID invalidates the persisted meter state even if the filename is unchanged",
            switched.ResumeScan((long)(updated.Length * Player.SampleRate), ref position, ref detector) == 0);
        string[] files = Directory.GetFiles(MixerPointCache.Folder, "*.scanpt");
        foreach (var file in files)
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite);
            int digest = stream.ReadByte();
            stream.Position = 0;
            stream.WriteByte((byte)(digest ^ 1));
        }
        using var damaged = new StemService(C64Roms.None, Player.SampleRate);
        var fallback = new ExportReuse(damaged, updated, sources);
        var retry = MasterCheck.Measure(updated, null, default, null, fallback);
        check("corrupt meter checkpoints fall back to a clean full measurement",
            files.Length > 0 && fallback.ReusedFrames == 0 && retry.Lufs == full.Lufs &&
            retry.TruePeakDb == full.TruePeakDb && retry.Issues.SequenceEqual(full.Issues));
        ExportReuse.Clear(damaged, levels: false);
        check("clearing checkpoints removes the persisted meter data",
            Directory.GetFiles(MixerPointCache.Folder, "*.scanpt").Length == 0);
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
        const int boundary = 23457;
        var originalMeter = new MasterCheck();
        originalMeter.Add(stereo.AsSpan(0, 2 * boundary), 0.6f);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        originalMeter.SaveState(writer);
        buffer.Position = 0;
        using var reader = new BinaryReader(buffer);
        var reloaded = MasterCheck.LoadState(reader, boundary);
        originalMeter.Add(stereo.AsSpan(2 * boundary), 0.45f);
        reloaded.Add(stereo.AsSpan(2 * boundary), 0.45f);
        var direct = originalMeter.Finish();
        var restored = reloaded.Finish();
        check("restoring mid-window preserves the active stereo, bass and limiter warnings and partial energy",
            restored.Issues.Count >= 3 && restored.Issues.SequenceEqual(direct.Issues) && direct.Lufs == restored.Lufs &&
            direct.ReductionDb == restored.ReductionDb && direct.TruePeakDb == restored.TruePeakDb);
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
