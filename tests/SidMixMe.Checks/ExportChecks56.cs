using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ExportChecks56
{
    internal static async Task Run(Action<string, bool> check)
    {
        var folder = Directory.CreateTempSubdirectory("sidmixme-restore-");
        try
        {
            string At(string name) => Path.Combine(folder.FullName, name);
            string source = At("test.sid"), queue = At("queue.json"), wav = At("part.wav");
            File.WriteAllBytes(source, MixChecks.Tune(beat: false));
            var selected = new MixRange(0.25, 2.25);
            var mix = new Mix
            {
                Clips = [new Clip { Title = "Tone", Length = 3, Out = 3, File = source, Song = 1, Filter = 0.1 }],
                Markers = [new(0.1, "Early", 1), new(0.25, "Start", 3), new(1.25, "Middle", 2), new(2.25, "After", 1)],
                Range = selected
            };
            var snapshot = mix.ToJson();
            var restored = Mix.FromJson(snapshot);
            check("markers and selected times survive a project round-trip",
                mix.Markers.SequenceEqual(restored.Markers) && restored.Range == selected && Mix.FromJson("{}").Range is null);
            foreach (var invalid in new[] { """{"Range":{"From":2,"To":1}}""", """{"Markers":[{"At":10,"Name":"A","Colour":-1}]}""" })
            {
                bool bad = false;
                try { Mix.FromJson(invalid); }
                catch (InvalidDataException) { bad = true; }
                check("invalid time selection or marker is rejected", bad);
            }
            using var stems = new StemService(C64Roms.None, Player.SampleRate);
            await MixExport.ToFile(mix, stems, At("full.wav"), null, default);
            var options = new AudioExportOptions(Cue: true, Tracklist: true, Range: selected, MarkerChapters: true,
                Additional: AudioFormats.Mp3 | AudioFormats.Flac);
            check("selection controls size and source chapter offsets",
                Math.Abs(AudioExportOptions.EstimatedMiB(mix, ".wav", false, selected) * 1048576 - 2 * Player.SampleRate * 6) < 1 &&
                ExportFiles.ChaptersOf(mix, options with { MarkerChapters = false }, 3) is [{ Title: "Tone", Start: 0 }]);
            using (var first = new AudioExportQueue(stems, queue))
            {
                first.Enqueue(wav, snapshot, options, paused: true);
                check("queue snapshots are durable before the first block", File.Exists(queue) && first.CanRestore);
                using var second = new AudioExportQueue(stems, queue);
                check("a second queue cannot claim active exports", !second.CanRestore && second.Jobs.Count == 0);
                await first.CancelAll(suspend: true);
            }

            SavedExport interrupted;
            long bytes;
            using (var next = new AudioExportQueue(stems, queue))
            {
                check("a restart offers interrupted jobs without writing any files",
                    !next.Active && next.Jobs is [{ Status.State: ExportState.Interrupted }] && !File.Exists(wav));
                var job = next.Retry(next.Jobs.Single());
                await job.Completion.WaitAsync(TimeSpan.FromSeconds(90));
                if (job.Status.State != ExportState.Complete) throw new InvalidOperationException(job.Status.Error);
                var pcm = FileChecks.ReadWav(wav);
                var full = FileChecks.ReadWav(At("full.wav"));
                check("the selected stereo frames equal the same passage in the full processed WAV",
                    pcm.Length == 4 * Player.SampleRate && full.AsSpan(Player.SampleRate / 2, pcm.Length).SequenceEqual(pcm));
                FileChecks.Exports(check, wav, At("part.flac"), At("part.mp3"));
                check("CUE and timeline markers count from zero and exclude both out-of-range markers",
                    File.ReadAllLines(At("part.txt")).SequenceEqual(["00:00 Start", "00:01 Middle"]) &&
                    File.ReadAllLines(At("part.cue")).Where(line => line.Contains("INDEX 01"))
                        .SequenceEqual(["    INDEX 01 00:00:00", "    INDEX 01 00:01:00"]));
                bytes = job.Bytes;
                interrupted = job.Save() with
                {
                    State = ExportState.Running, Snapshot = snapshot, Outputs = job.Outputs, Sources = job.Sources, Bytes = 0
                };
            }
            using (var history = new AudioExportQueue(stems, queue))
            {
                var job = history.Jobs.Single();
                check("successful exports retain duration and combined size without keeping the project",
                    job.Status.State == ExportState.Complete && job.Status.Active > TimeSpan.Zero && job.Bytes == bytes &&
                    bytes == folder.EnumerateFiles("part.*").Sum(f => f.Length) && job.Snapshot.Length == 0);
            }

            // Recreate the boundary between two final file moves. Only one
            // encoder should open and the prior primary must never be replaced.
            File.WriteAllText(queue, JsonSerializer.Serialize(new[] { interrupted }, Mix.Json));
            var stamp = File.GetLastWriteTimeUtc(wav);
            File.Delete(At("part.flac"));
            var original = File.ReadAllBytes(source);
            var written = File.GetLastWriteTimeUtc(source);
            var replacement = original.ToArray();
            replacement[^1] ^= 1;
            File.WriteAllBytes(source, replacement);
            File.SetLastWriteTimeUtc(source, written);
            using (var resumed = new AudioExportQueue(stems, queue))
            {
                var mismatch = resumed.Retry(resumed.Jobs.Single());
                await mismatch.Completion.WaitAsync(TimeSpan.FromSeconds(10));
                check("a replaced SID cannot silently change one format on retry",
                    mismatch.Status.State == ExportState.Failed && mismatch.Status.Error?.Contains("SID changed") == true &&
                    !File.Exists(At("part.flac")) && File.GetLastWriteTimeUtc(wav) == stamp);
                File.WriteAllBytes(source, original);
                var job = resumed.Retry(mismatch);
                await job.Completion.WaitAsync(TimeSpan.FromSeconds(90));
                check("retry keeps already published formats and recreates the missing one",
                    job.Status.State == ExportState.Complete && File.Exists(At("part.flac")) && File.GetLastWriteTimeUtc(wav) == stamp);
            }
            File.WriteAllText(queue, JsonSerializer.Serialize(new[] { interrupted }, Mix.Json));
            File.WriteAllText(wav, "keep my newer file");
            using var changed = new AudioExportQueue(stems, queue);
            var denied = changed.Retry(changed.Jobs.Single());
            await denied.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            check("a newer destination survives a retry after restart",
                denied.Status.State == ExportState.Failed && File.ReadAllText(wav) == "keep my newer file");
        }
        finally { folder.Delete(true); }
    }
}
