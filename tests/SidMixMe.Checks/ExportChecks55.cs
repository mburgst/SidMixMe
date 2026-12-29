using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ExportChecks55
{
    public static async Task Run(Action<string, bool> check)
    {
        Levels(check);
        var dir = Directory.CreateTempSubdirectory("sidmixme-queue-");
        try
        {
            string FileAt(string file) => Path.Combine(dir.FullName, file);
            string source = FileAt("original.sid"), wav = FileAt("mix.wav");
            File.WriteAllBytes(source, MixChecks.Tune(beat: false));
            var mix = new Mix { Clips = [new Clip { File = source, Song = 1, Title = "Tone", Length = 2, Out = 2 }] };
            using var stems = new StemService(C64Roms.None, Player.SampleRate);
            var (report, plan) = await MixExport.Check(mix, stems, null, default);
            check("review uses the rendered stereo mix", report.Lufs is not null && double.IsFinite(report.TruePeakDb) && plan.Length == 2);
            var options = new AudioExportOptions(Additional: AudioFormats.Wav | AudioFormats.Flac | AudioFormats.Mp3, TargetLufs: -22);
            check("size covers exactly the selected output formats",
                options.Extensions(".WAV").SequenceEqual([".WAV", ".flac", ".mp3"])
                && options.TotalMiB(mix, ".wav") == new[] { ".wav", ".flac", ".mp3" }.Sum(e => AudioExportOptions.EstimatedMiB(mix, e, false)));
            bool refused = false;
            try { AudioExportOptions.RequireSpace(120, 100); }
            catch (IOException) { refused = true; }
            check("storage preflight refuses a volume too small for the selected formats", refused);
            var queue = new AudioExportQueue(stems);
            string snapshot = mix.ToJson();
            var job = queue.Enqueue(wav, snapshot, options, paused: true);
            string blocked = FileAt("blocked.wav");
            File.WriteAllText(FileAt("blocked.flac"), "keep");
            var failed = queue.Enqueue(blocked, snapshot, options);
            mix.Clips[0].Out = 1;
            check("a paused queue item holds later snapshots and publishes no files",
                job.Status.State == ExportState.Paused && failed.Status.State == ExportState.Queued && !File.Exists(wav));
            job.Resume();
            await failed.Completion.WaitAsync(TimeSpan.FromSeconds(60));
            check("one stereo pass per format group preserves the duration at queue time",
                job.Status is { State: ExportState.Complete, Fraction: 1, Report: not null } && job.Status.Timings.Contains("Writing")
                && File.Exists(wav) && FileChecks.ReadWav(wav).Length == 4 * Player.SampleRate);
            if (job.Status.State != ExportState.Complete) throw new InvalidOperationException(job.Status.Error);
            FileChecks.Exports(check, wav, FileAt("mix.flac"), FileAt("mix.mp3"));
            var rendered = new MasterCheck();
            rendered.Add(FileChecks.ReadWav(wav).Select(s => s / 8388608f).ToArray(), 1);
            MasterReport got = rendered.Finish();
            check("normalised PCM matches the measured gain and remains below the true peak ceiling",
                Math.Abs(got.Lufs!.Value - report.Lufs!.Value - report.GainDb(-22)) < 0.05 && got.TruePeakDb <= -0.99);
            check("an existing companion format prevents all output", failed.Status.State == ExportState.Failed
                && !File.Exists(blocked) && File.ReadAllText(FileAt("blocked.flac")) == "keep");
            File.Delete(FileAt("blocked.flac"));
            var retry = queue.Retry(failed);
            await retry.Completion.WaitAsync(TimeSpan.FromSeconds(60));
            check("retry writes the unedited snapshot", retry.Status.State == ExportState.Complete
                && File.ReadAllBytes(blocked).SequenceEqual(File.ReadAllBytes(wav)));
            var cancel = queue.Enqueue(FileAt("cancel.wav"), snapshot, options, paused: true);
            await queue.CancelAll().WaitAsync(TimeSpan.FromSeconds(5));
            check("cancelling while paused closes the queue and removes staged outputs",
                cancel.Status.State == ExportState.Cancelled && !queue.Active && !File.Exists(cancel.Path) && !dir.EnumerateDirectories(".sidmixme-*").Any());
            queue.ClearFinished();
            check("clear removes finished entries", queue.Jobs.Count == 0);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void Levels(Action<string, bool> check)
    {
        const int rate = Player.SampleRate;
        float[] Tone(double hz, double scale)
        {
            float[] stereo = new float[rate * 2];
            for (int i = 0; i < rate; i++)
            {
                double edge = Math.Min(1, Math.Min(i, rate - 1 - i) / 100.0);
                stereo[2 * i] = stereo[2 * i + 1] = (float)(edge * scale * Math.Sin(Math.Tau * hz * i / rate + Math.PI / 4));
            }
            return stereo;
        }
        var meter = new MasterCheck();
        float[] high = Tone(rate / 4.0, 0.95);
        for (int i = 0; i < high.Length; i += 1022) meter.Add(high.AsSpan(i, Math.Min(1022, high.Length - i)), 1);
        var sharp = meter.Finish();
        check("fourfold interpolation detects a known intersample peak across uneven blocks",
            high.Max() < 0.68 && Math.Abs(sharp.TruePeakDb - 20 * Math.Log10(0.95)) < 0.04 && sharp.Issues.Any(i => i.Message.StartsWith("True peak")));
        check("a boost never exceeds -1 dBTP", sharp.GainDb(-8) + sharp.TruePeakDb <= -0.999);
        var stable = new MasterCheck();
        stable.Add(Tone(1000, 0.1), 1);
        check("stereo -20 dBFS at 1 kHz is close to -20 LUFS", Math.Abs(stable.Finish().Lufs!.Value + 20) < 0.12);
        var steps = new MasterCheck();
        steps.Add(Tone(1000, 0.04), 1);
        steps.Add(Tone(1000, 0.4), 0.5f);
        steps.Add(new float[rate * 3], 1);
        var result = steps.Finish();
        check("silence, a level step and limiter activity are timestamped",
            result.ReductionDb is > 6 and < 6.1 && result.Issues.Any(i => i.Message.StartsWith("Limiter") && i.At == 1)
            && result.Issues.Any(i => i.Message.Contains("silence") && i.At == 2)
            && result.Issues.Any(i => i.Message.Contains("Level change") && Math.Abs(i.At - 1) < 0.4));
    }
}
