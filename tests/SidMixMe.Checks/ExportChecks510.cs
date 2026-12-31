using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ExportChecks510
{
    internal static async Task Run(Action<string, bool> check, string folder, Mix mix, StemService stems)
    {
        string At(string file) => Path.Combine(folder, file);
        var options = new AudioExportOptions(Report: true, Additional: AudioFormats.Flac, TargetLufs: -19,
            Range: new(0.25, 2.25));
        string wav = At("existing.wav"), journal = At("queue510.json"), retry = At("different.wav");
        string snapshot = mix.ToJson();
        File.WriteAllText(wav, "old-file");
        DateTime date = File.GetLastWriteTimeUtc(wav);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        string orphan, retained, foreign;
        using (var queue = new AudioExportQueue(stems, journal))
        {
            bool refused = false;
            try { await queue.EnqueueAsync(wav, snapshot, options, cancel.Token); }
            catch (OperationCanceledException) { refused = true; }
            check("cancelling the initial fingerprint adds no job", refused && queue.Jobs.Count == 0);
            var held = await queue.EnqueueAsync(wav, snapshot, options, default, paused: true);
            check("the queued snapshot fingerprints its destination before the first block",
                held.Save().Original?.Digest == ExportFiles.Stamp.Read(wav, hash: true)?.Digest);
            File.WriteAllText(wav, "new-file");
            File.SetLastWriteTimeUtc(wav, date);
            string recovery = Directory.CreateDirectory(journal + ".resume").FullName;
            retained = held.Prefix + "-0.pcm";
            orphan = Path.Combine(recovery, Guid.NewGuid().ToString("N") + "-1.state.tmp");
            foreign = Path.Combine(recovery, "unrelated.pcm");
            foreach (var file in new[] { retained, orphan, foreign }) File.WriteAllText(file, "sample");
            using (var other = new AudioExportQueue(stems, journal))
                check("a second queue cannot prune a live owner's recovery", !other.CanRestore && File.Exists(orphan));
            await queue.CancelAll(suspend: true);
        }
        using var restarted = new AudioExportQueue(stems, journal);
        check("restart reclaims orphaned checkpoints only", !File.Exists(orphan) && File.Exists(retained) && File.Exists(foreign));
        var job = restarted.Retry(restarted.Jobs.Single());
        await job.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        check("same timestamp and length cannot hide a replaced destination across restart",
            job.Status.State == ExportState.Failed && File.ReadAllText(wav) == "new-file" && !File.Exists(At("existing.flac")));
        bool collision = false;
        try { restarted.Retry(job, wav); }
        catch (IOException) { collision = true; }
        check("retry as refuses occupied destinations and retains the original job", collision && restarted.Jobs.Contains(job));

        string reportPath = At("different.report.json");
        check("preflight reserves report names", ExportReview.Inspect(mix, retry, options, [reportPath], default)
            .Any(p => p.Blocks && p.Area == ReviewArea.Output && p.Message.Contains("different.report.json")));
        check("recovery space is shared across formats and respects the selection",
            Math.Abs(options.RecoveryMiB(mix, ".wav") * 1048576 - 2 * Player.SampleRate * 8) < 1 &&
            Math.Abs((options with { Additional = AudioFormats.None }).RecoveryMiB(mix, ".wav") * 1048576 - 2 * Player.SampleRate * 6) < 1);
        MasterReportCache.Clear();
        var replacement = restarted.Retry(job, retry);
        await replacement.Completion.WaitAsync(TimeSpan.FromSeconds(90));
        if (replacement.Status.State != ExportState.Complete) throw new InvalidOperationException(replacement.Status.Error);
        check("retry as preserves snapshot, existing destinations and unrelated data", replacement.Snapshot == snapshot &&
            File.ReadAllText(wav) == "new-file" && File.Exists(foreign) && !File.Exists(retained) && replacement.VerifyOutputHashes() is null);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(reportPath));
        var root = doc.RootElement;
        var master = replacement.Status.Report!;
        var gain = master.GainDb(-19);
        var entries = root.GetProperty("Files").EnumerateArray().ToArray();
        check("the report includes selected frames, post-gain levels and exact per-file checksums",
            entries.Length == 2 && entries.All(item => item.GetProperty("Sha256").GetString() ==
                ExportFiles.Stamp.Read(At(item.GetProperty("Name").GetString()!), hash: true)?.Digest) &&
            root.GetProperty("Frames").GetInt64() == 2 * Player.SampleRate &&
            root.GetProperty("IntegratedLufs").GetDouble() == master.Lufs + gain &&
            root.GetProperty("TruePeakDbtp").GetDouble() == master.TruePeakDb + gain);

        // A fresh service has no in-memory reports or DSP checkpoints.
        using (var fresh = new StemService(C64Roms.None, Player.SampleRate))
        {
            int steps = 0;
            var (report, _) = await MixExport.Check(Mix.FromJson(snapshot), fresh,
                (stage, _) => { if (stage == "Checking levels") steps++; }, default, options.Range);
            check("a fresh session reuses a complete verified measurement", steps == 1 && MasterReportCache.Bytes > 0 &&
                report.Lufs == master.Lufs && report.TruePeakDb == master.TruePeakDb && report.Issues.SequenceEqual(master.Issues));
        }
        string saved = Directory.GetFiles(MasterReportCache.Folder, "*.levels").Single();
        byte[] damaged = File.ReadAllBytes(saved);
        damaged[^1] ^= 1;
        File.WriteAllBytes(saved, damaged);
        using (var fresh = new StemService(C64Roms.None, Player.SampleRate))
        {
            int steps = 0;
            var (report, _) = await MixExport.Check(Mix.FromJson(snapshot), fresh,
                (stage, _) => { if (stage == "Checking levels") steps++; }, default, options.Range);
            check("a corrupt measurement triggers an exact rescan and repair", steps > 1 &&
                report.TruePeakDb == master.TruePeakDb && MasterReportCache.Read(Path.GetFileNameWithoutExtension(saved)) != null);
            ExportReuse.Clear(fresh, true);
            check("level cleanup preserves exports and recovery", MasterReportCache.Bytes == 0 &&
                File.Exists(reportPath) && File.Exists(foreign));
        }
    }
}
