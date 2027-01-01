using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ExportChecks57
{
    internal static async Task Run(Action<string, bool> check)
    {
        var folder = Directory.CreateTempSubdirectory("sidmixme-checkpoints-");
        try
        {
            string FileAt(string name) => Path.Combine(folder.FullName, name);
            string source = FileAt("original.sid"), later = FileAt("later.sid");
            byte[] sid = MixChecks.Tune(beat: false);
            File.WriteAllBytes(source, sid);
            var first = new Clip
            {
                File = source, Song = 1, Title = "Tone", Length = 4, Out = 3.2, Bpm = 145,
                Filter = -0.22, Mid = new Band { Gain = 1.15 }, FadeOut = new BlendMark(1.1, 3.2, Echo: true),
                Volume = new Curve { Points = [new(0, 0.78), new(3.2, 1.12)] }
            };
            var next = new Clip { File = source, Song = 1, Title = "Next", Length = 4, Out = 1.8, Start = 2.45 };
            var mix = new Mix { Clips = [next, first], Gain = 16 };
            var range = new MixRange(2.5061, 3.7281);
            var options = new AudioExportOptions(Range: range);
            using var stems = new StemService(C64Roms.None, Player.SampleRate);
            await MixExport.ToFile(mix, stems, FileAt("full.wav"), null, default);
            var full = FileChecks.ReadWav(FileAt("full.wav"));
            await ExportChecks59.Run(check, folder.FullName, mix, stems, full);
            await MonitorChecks516.Run(check, mix, stems, FileAt("context.wav"));
            // A missing file after the selection cannot affect this excerpt. A clip
            // just inside the limiter's lookahead must still be included.
            var future = new Clip { File = later, Song = 1, Length = 2, Out = 2, Start = 9 };
            mix.Clips.Insert(1, future);
            check("range preparation skips later SIDs", MixExport.Required(mix, range).SequenceEqual([next, first]));
            future.Start = range.To + 0.001;
            check("range preparation preserves limiter lookahead", MixExport.Required(mix, range).Length == 3);
            future.Start = 9;
            var (report, plan) = await MixExport.Check(mix, stems, null, default, range);
            var window = ExportWindow.Of(plan.Length, range);
            var history = new ExportReuse(stems, plan, new Dictionary<string, string> { [source] = MixFile.Md5Of(sid) });
            var renderer = new MixRenderer(Player.SampleRate);
            long start = history.Resume(window.Start, ref renderer);
            check("the next excerpt resumes within one block of the requested start", start > 0 && window.Start - start < ExportWindow.Block);
            var cold = MasterCheck.Measure(plan, null, default, range);
            check("resumed and cold loudness, peak and limiter measurements agree",
                report.Lufs == cold.Lufs && report.TruePeakDb == cold.TruePeakDb && report.ReductionDb == cold.ReductionDb &&
                cold.Issues.SequenceEqual(report.Issues));
            await MixExport.ToFile(mix, stems, FileAt("excerpt.wav"), options, null, default);
            var part = FileChecks.ReadWav(FileAt("excerpt.wav"));
            check("a resumed cut including EQ, filter, limiter and echo tails matches the full stereo output exactly",
                part.Length == (window.End - window.Start) * 2 && part.Any(s => s != 0) &&
                full.AsSpan((int)window.Start * 2, part.Length).SequenceEqual(part));
            mix.Markers.Add(new(3.1, "Entrance", 1));
            var encoded = await MixExport.Write(mix, stems, FileAt("normal.wav"), options with { TargetLufs = -18 }, null, null, default);
            check("normalised export reuses the measured master after a marker edit", ReferenceEquals(report, encoded));
            var shortened = await MixExport.Check(mix, stems, null, default, range with { To = 3.6 });
            check("a different range requires its own measurements", !ReferenceEquals(report, shortened.Report));
            first.Bass.Gain = 0.8;
            var changedPlan = MixPlan.Create(mix, c => new ClipSound(c == future ? null :
                plan.Clips.First(p => p.Clip.Id == c.Id).Sound, true, true, 1, null));
            var changed = new ExportReuse(stems, changedPlan, new Dictionary<string, string> { [source] = MixFile.Md5Of(sid) });
            check("an earlier filter edit invalidates all later checkpoints", changed.Resume(window.Start, ref renderer) == 0);
            var edited = await MixExport.Check(mix, stems, null, default, range);
            check("editing a previous filter invalidates the loudness report", !ReferenceEquals(report, edited.Report));
            first.Bass.Gain = 1;
            var before = File.GetLastWriteTimeUtc(source);
            var other = sid.ToArray();
            other[0x16] ^= 1; // Change a title byte, preserving the executable SID data.
            File.WriteAllBytes(source, other);
            File.SetLastWriteTimeUtc(source, before);
            var rechecked = await MixExport.Check(mix, stems, null, default, range);
            check("a different source with the same size and timestamp invalidates measured levels", !ReferenceEquals(report, rechecked.Report));

            mix.Options = new AutoMixOptions(TargetSeconds: 100);
            first.Md5 = MixFile.Md5Of(sid);
            next.Speed = 1.3;
            mix.Setlist.Add(new Clip { File = FileAt("new.sid"), Length = 2, Out = 2 });
            mix.Markers.Add(new(120, "Past end", 0));
            File.WriteAllText(FileAt("review.flac"), "keep");
            var problems = ExportReview.Inspect(mix, FileAt("review.wav"), new(Additional: AudioFormats.Flac), [], default);
            check("preflight groups changed and missing SIDs, timing, markers, tempo, setlist, transitions and destination conflicts",
                problems.Count(p => p.Blocks && p.Area == ReviewArea.Source) == 2 &&
                problems.Any(p => p.Area == ReviewArea.Output && p.Blocks) &&
                new[] { ReviewArea.Duration, ReviewArea.Marker, ReviewArea.Tempo, ReviewArea.Setlist, ReviewArea.Transition }
                    .All(area => problems.Any(p => p.Area == area && !p.Blocks)));
            var conflict = ExportReview.Inspect(mix, FileAt("another.wav"), new(Tracklist: true), [FileAt("another.txt")], default);
            check("preflight reserves companion names of other queued jobs", conflict.Any(p => p.Area == ReviewArea.Output && p.Blocks));
            var enormous = new Mix { Clips = [new() { File = later, Length = 9000, Out = 9000 }] };
            bool refused = false;
            try { await MixExport.ToFile(enormous, stems, FileAt("too-long.wav"), null, default); }
            catch (InvalidOperationException ex) { refused = ex.Message.Contains("FLAC"); }
            ExportReview.ValidateFormat(enormous, "ok.flac", new());
            ExportReview.ValidateFormat(enormous, "short.wav", options);
            check("WAV length is checked before any SID access and FLAC or a short excerpt is allowed", refused && !File.Exists(FileAt("too-long.wav")));
        }
        finally { folder.Delete(recursive: true); }
    }
}
