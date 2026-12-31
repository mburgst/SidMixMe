using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ExportChecks59
{
    internal static async Task Run(Action<string, bool> check, string folder, Mix mix, StemService stems, int[] full)
    {
        string At(string name) => Path.Combine(folder, name);
        await ExportChecks510.Run(check, folder, mix, stems);
        CancelDuringVerification(check, At("cancel-check.wav"));
        var range = new MixRange(0.2318, 4.0);
        string snapshot = mix.ToJson();
        var window = ExportWindow.Of(AutoMix.Duration(mix.Clips), range);
        foreach (var mode in new[] { "wav", "multi", "corrupt" })
        {
            string path = At($"resume-{mode}.wav"), queue = At($"{mode}.json");
            var options = new AudioExportOptions(Range: range, Additional: mode == "multi"
                ? AudioFormats.Mp3 | AudioFormats.Flac : AudioFormats.None);
            // Simulate process loss after a committed checkpoint plus an uncommitted tail.
            var pending = new SavedExport(path, snapshot, options, null, ExportState.Running, DateTime.UtcNow, default,
                0, null, null, Recovery: Guid.NewGuid());
            var task = new AudioExportJob(pending, () => { }, queue + ".resume");
            using var cancel = new CancellationTokenSource();
            void Interrupt(string stage, double share)
            {
                if (stage == "Writing mix" && share >= 0.74) cancel.Cancel();
            }
            try { await MixExport.Write(mix, stems, path, options, Interrupt, null, cancel.Token, task); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            var pcm = task.Prefix + "-0.pcm";
            check($"{mode} keeps a private recoverable checkpoint without exposing partial exports",
                !File.Exists(path) && File.Exists(pcm) && File.Exists(task.Prefix + "-0.state"));
            if (mode == "corrupt")
            {
                using var bad = File.Open(pcm, FileMode.Open, FileAccess.ReadWrite);
                int first = bad.ReadByte();
                bad.Position = 0;
                bad.WriteByte((byte)(first ^ 1));
            }
            File.WriteAllText(queue, JsonSerializer.Serialize(new[] { task.Save() }, Mix.Json));
            using var fresh = new StemService(C64Roms.None, Player.SampleRate);
            using var jobs = new AudioExportQueue(fresh, queue);
            var job = jobs.Retry(jobs.Jobs.Single());
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(90));
            if (job.Status.State != ExportState.Complete) throw new InvalidOperationException(job.Status.Error);
            var actual = FileChecks.ReadWav(path);
            check($"{mode} restart preserves exact EQ, echo and limiter samples and releases recovery files",
                (mode == "corrupt" ? job.ReusedFrames == 0 : job.ReusedFrames > 0 && job.ReusedFrames < window.End - window.Start)
                && actual.Length == 2 * (window.End - window.Start)
                && full.AsSpan((int)window.Start * 2, actual.Length).SequenceEqual(actual) && !Directory.Exists(queue + ".resume"));
            if (mode == "multi")
                FileChecks.Exports(check, path, Path.ChangeExtension(path, ".flac"), Path.ChangeExtension(path, ".mp3"));

            var saved = job.Outputs![path];
            var history = new AudioExportJob(job.Save(), () => { });
            check("verify completed exports after reopening the queue", history.CanVerify && history.VerifyOutputHashes() is null);
            var prior = File.GetLastWriteTimeUtc(path);
            byte[] wave = File.ReadAllBytes(path);
            wave[80] ^= 1;
            File.WriteAllBytes(path, wave);
            File.SetLastWriteTimeUtc(path, prior);
            check("same-size audio replacement is detected despite restored mtime", saved.Digest is not null && !saved.Matches(path) &&
                history.VerifyOutputHashes()?.Contains(path) == true);
            using (var truncated = File.OpenWrite(path)) truncated.SetLength(48);
            bool rejected = false;
            try { AudioIntegrity.Verify(path, actual.Length / 2); }
            catch (InvalidDataException) { rejected = true; }
            check("post-write validation detects truncated audio", rejected);
        }
        await ExportChecks511.Run(check, folder, mix, stems, full);
    }

    private static void CancelDuringVerification(Action<string, bool> check, string path)
    {
        string sidecar = Path.ChangeExtension(path, ".txt");
        File.WriteAllBytes(path, new byte[512 * 1024]);
        var original = ExportFiles.Stamp.Read(path, hash: true);
        using var cancel = new CancellationTokenSource();
        bool journaled = false, cancelled = false, exposed = false;
        using var files = new ExportFiles(path, new(Tracklist: true), ready: _ => journaled = true);
        File.WriteAllText(files.Main, "replacement");
        int polls = 0;
        void Wait()
        {
            if (!journaled) return;
            exposed |= File.Exists(sidecar);
            // Stop partway through re-reading the old output, after the new
            // checksums were saved but before either file should become visible.
            if (++polls == 3) cancel.Cancel();
        }
        try { files.Finish([], new("cancel"), cancel.Token, Wait); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { cancelled = true; }
        check("cancelling during destination hashing preserves the original and keeps side files private",
            cancelled && !exposed && !File.Exists(sidecar) && File.Exists(files.Main) &&
            ExportFiles.Stamp.Read(path, hash: true) == original);
    }
}
