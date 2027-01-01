using System.Text.Json;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class SampleChecks513
{
    internal static void Run(Action<string, bool> check)
    {
        Directory.CreateDirectory(AppFolders.Data);
        string file = Path.Combine(AppFolders.Data, $"voice-{Guid.NewGuid():N}.sid");
        try
        {
            File.WriteAllBytes(file, MixChecks.Tune(true));
            var mix = DjEditorChecks512.Fixture();
            var host = mix.Decks.First();
            var src = mix.Decks.Last();
            src.File = file;
            var entry = DjMix.Capture(src, 1, VoiceRole.Drums, 2.3, 0.5, "Pulse") with { Favourite = true, Rating = 5 };
            var settings = new Settings { Samples = [entry], UseLibrarySamples = true, Intensity = SampleIntensity.Creative, SampleGap = 9 };
            var loaded = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!;
            check("favourites, ratings, categories and spacing persist in local settings",
                loaded.UseLibrarySamples && loaded.Samples.Single() == entry && entry.From == 2 && entry.Period == 1
                && loaded.Defaults.Blend is { SampleGap: 9, Intensity: SampleIntensity.Creative });
            check("validate the content, oscillator, chip and subtune of each bookmark",
                LibrarySample.Available([entry, entry with { Voice = 4 }, entry with { Song = 2 },
                    entry with { Chips = 2 }, entry with { Rating = 6 }], default).SequenceEqual([entry]));

            var options = new AutoMixOptions(DjMix: true) { LocalSamples = [entry], Intensity = SampleIntensity.Creative };
            var solo = new Mix { Clips = [host], Options = options };
            string before = solo.ToJson();
            check("private source paths are not part of project settings", !before.Contains(Path.GetFileName(file))
                && Mix.FromJson(before).Options == options with { LocalSamples = null });
            host.Speed = 1.05;
            var insert = DjMix.PlaceLibrarySample(solo, entry, 2.1, 4, 10);
            SampleChecks514.Run(check, entry, insert);
            check("library preview and drop snap to the host grid and use its tempo on lane three",
                insert.Lane == 2 && Math.Abs(insert.Start * host.Speed - 2) < 1e-6 && Math.Abs(insert.Speed - host.Speed) < 1e-6
                && insert.KeepPitch && !MixUpdate.StillAutomatic(insert) && DjMix.SampleInfo(insert) == (1, 1, 4)
                && insert.Tracks.Count(t => !t.Mute) == 1 && solo.Clips.Count == 1);
            bool Rejected(LibrarySample e)
            {
                try { DjMix.PlaceLibrarySample(solo, e, 2.1, 4, 10); return false; }
                catch (InvalidOperationException) { return true; }
            }
            check("private inserts obey local tempo limits and compatible keys",
                Rejected(entry with { ProtectTempo = true }) && Rejected(entry with { Role = VoiceRole.Bass, Key = "C#m" }));
            solo.Clips.Add(insert);
            check("a drop cannot overlap another sample", Rejected(entry));
            var audition = DjMix.SampleAtTempo(solo, entry, 2.1, 10);
            check("solo can follow the playhead tempo even inside another sample",
                Math.Abs(audition.Speed - host.Speed) < 1e-6 && audition.KeepPitch && audition.Sample == null
                && audition.Tracks.Count(t => !t.Mute) == 1);
            solo.Clips.Remove(insert);
            host.Speed = 1;
            var cells = new DjCell[6];
            cells[5] = new(0xff, 0, 1, 60);
            host.Analysis = host.Analysis! with { Patterns = new(3, cells, [100, 100]) };
            check("reject a borrowed bass one semitone from a sustained lead",
                Rejected(entry with { Role = VoiceRole.Bass, Cell = new(3, 0, 2, 36) }) &&
                !Rejected(entry with { Role = VoiceRole.Bass, Cell = new(3, 0, 1, 36) }));
            host.Analysis = host.Analysis with { Patterns = null };
            DjMix.ArrangeSamples(solo.Clips, options.Blend);
            check("one compatible host can use an external favourite without repeating the same loop",
                solo.Clips.Count == 2 && solo.Clips.Last().File == file);

            Clip[] Plan(SampleIntensity mode, int gap = 0)
            {
                var two = DjEditorChecks512.Fixture();
                DjMix.ArrangeSamples(two.Clips, two.Options!.Blend with { Intensity = mode, SampleGap = gap });
                return [.. two.Clips.Where(c => c.Sample != null).OrderBy(c => c.Start)];
            }
            var subtle = Plan(SampleIntensity.Subtle);
            var balanced = Plan(SampleIntensity.Balanced);
            var creative = Plan(SampleIntensity.Creative);
            check("sample intensity changes density and keeps a gap between inserts",
                subtle.Length == 1 && balanced.Length == 2 && creative.Length > balanced.Length
                && creative.Zip(creative.Skip(1)).All(p => p.Second.Start - MixPlan.EndOf(p.First) >= 3 - 1e-6)
                && Plan(SampleIntensity.Creative, 90).Length == 1);

            File.WriteAllBytes(file, MixChecks.Tune(true, 23));
            check("skip changed SID data even when the file size is unchanged", LibrarySample.Available([entry], default).Length == 0);
            File.Delete(file);
            check("a missing bookmarked SID does not abort planning", LibrarySample.Available([entry], default).Length == 0);
        }
        finally { File.Delete(file); }
    }
}
