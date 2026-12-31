using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class ExportChecks511
{
    internal static async Task Run(Action<string, bool> check, string folder, Mix mix, StemService stems, int[] full)
    {
        string At(string name) => Path.Combine(folder, name);
        ExportReuse.Clear(stems, false);
        ExportReuse.Clear(stems, true);
        var range = new MixRange(2.61, 3.68);
        var (original, plan) = await MixExport.Check(mix, stems, null, default, range);
        var window = ExportWindow.Of(plan.Length, range);
        long boundary = window.Start / ExportWindow.Block * ExportWindow.Block;
        string copy = At("moved.sid");
        File.Copy(mix.Clips[0].File, copy);
        var moved = Mix.FromJson(mix.ToJson());
        foreach (var clip in moved.Clips)
        {
            clip.Title += " renamed";
            clip.Author = "New credit";
            clip.Lane = 1;
            clip.Colour = 5;
            clip.Id = Guid.NewGuid().ToString("N");
            clip.SourceId = Guid.NewGuid().ToString("N");
            clip.File = copy;
            clip.Locked = true;
        }
        var same = await MixExport.Check(moved, stems, null, default, range);
        check("metadata, colour, clip IDs and moving an unchanged SID preserve the measured master",
            ReferenceEquals(original, same.Report));

        using var fresh = new StemService(C64Roms.None, Player.SampleRate);
        var sources = new Dictionary<string, string> { [copy] = MixFile.Md5Of(copy)! };
        var renderer = new MixRenderer(Player.SampleRate);
        var memo = new ExportReuse(fresh, same.Plan, sources);
        check("a fresh session restores the closest cut even with new clip IDs",
            ExportReuse.Count(fresh).Points == 0 && MixerPointCache.Bytes > 0 &&
            memo.Resume(window.Start, ref renderer) == boundary);
        void Exact(string file, string description)
        {
            var samples = FileChecks.ReadWav(At(file));
            check(description, samples.Length == 2 * (window.End - window.Start) &&
                full.AsSpan((int)window.Start * 2, samples.Length).SequenceEqual(samples));
        }
        var options = new AudioExportOptions(Range: range);
        await MixExport.ToFile(moved, fresh, At("restored.wav"), options, null, default);
        Exact("restored.wav", "restoring EQ, filter, limiter, automation and echo from disk is sample-exact");

        // Test the prefix independently of source rendering. Each change must
        // reject the point even if supplied with the exact same PCM buffers.
        long AfterEdit(Action<Clip> edit)
        {
            var changed = Mix.FromJson(moved.ToJson());
            edit(changed.Clips.Single(c => c.Start == 0));
            int i = 0;
            var revised = MixPlan.Create(changed, _ =>
            {
                var old = same.Plan.Clips[i++];
                return new ClipSound(old.Sound, old.IsExact, true, 1, null);
            });
            return new ExportReuse(fresh, revised, sources).Resume(window.Start, ref renderer);
        }
        var map = new VoiceMap([new(0, 4, new(1, 2, 3, 0), VoiceNumbers.Auto)]);
        check("inactive analysis annotations preserve a checkpoint", AfterEdit(c => c.RoleMap = map) == boundary);
        check("tempo, chip model, loops, level, echo timing, voice routing and audible roles invalidate prior mixer state",
            AfterEdit(c => c.Speed = 1.1) == 0 &&
            AfterEdit(c => c.Sound = new() { Chip = ChipChoice.Mos6581 }) == 0 &&
            AfterEdit(c => c.Loop = new(0.5, 1.25, 2)) == 0 &&
            AfterEdit(c => c.LevelDb = -1) == 0 &&
            AfterEdit(c => c.Bpm = 120) == 0 &&
            AfterEdit(c => c.FadeOut = c.FadeOut! with { Voice = new(VoiceTransition.BassFirst, 2, TransitionShape.Linear) }) == 0 &&
            AfterEdit(c => c.RoleMap = map with { Solo = VoiceRole.Bass }) == 0);

        string saved = Directory.GetFiles(MixerPointCache.Folder, "*.mixpt").Single();
        byte[] damaged = File.ReadAllBytes(saved);
        damaged[^1] ^= 1;
        File.WriteAllBytes(saved, damaged);
        using var restarted = new StemService(C64Roms.None, Player.SampleRate);
        check("damaged mixer state is ignored", new ExportReuse(restarted, same.Plan, sources).Resume(window.Start, ref renderer) == 0);
        await MixExport.ToFile(moved, restarted, At("repaired.wav"), options, null, default);
        Exact("repaired.wav", "a corrupt checkpoint falls back to a sample-exact cold export");
        using var verifier = new StemService(C64Roms.None, Player.SampleRate);
        check("a cold export repairs invalid mixer state", new ExportReuse(verifier, same.Plan, sources).Resume(window.Start, ref renderer) == boundary);

        // Model the last complete periodic save before minute 55, inside a
        // silent stretch. Exercise seeking to a late cut without rendering an hour.
        long late = 55L * 60 * Player.SampleRate, interval = 256L * ExportWindow.Block;
        long near = late / interval * interval;
        var empty = new Dictionary<string, string>();
        var silence = new MixRenderer(Player.SampleRate);
        silence.Render(MixPlan.Empty, near - ExportWindow.Block, new float[2 * ExportWindow.Block]);
        new ExportReuse(restarted, MixPlan.Empty, empty).Remember(near, 0, silence);
        var resumed = new ExportReuse(verifier, MixPlan.Empty, empty).Resume(late, ref renderer);
        check("periodic saves allow a fresh session to skip to within 24 seconds of minute 55",
            resumed == near && late - resumed < 24L * Player.SampleRate);

        string foreign = Path.Combine(MixerPointCache.Folder, Path.GetRandomFileName() + ".mixpt");
        File.WriteAllText(foreign, "unrelated");
        try
        {
            ExportReuse.Clear(restarted, false);
            check("clearing checkpoints keeps unrelated files, levels and exported audio", MixerPointCache.Bytes == 0 &&
                ExportReuse.Count(restarted).Points == 0 && MasterReportCache.Bytes > 0 &&
                File.Exists(foreign) && File.Exists(At("restored.wav")));
        }
        finally { File.Delete(foreign); }

        ExportReuse.Clear(stems, true);
        var separate = new AudioExportOptions(Separate: true, TargetLufs: -18);
        await MixExport.ToFile(mix, stems, At("first-set.wav"), separate, null, default);
        int master = 0, one = 0, two = 0;
        void Count(string stage, double _)
        {
            if (stage == "Measuring mix") master++;
            else if (stage == "Measuring tune 1 of 2") one++;
            else if (stage == "Measuring tune 2 of 2") two++;
        }
        await MixExport.ToFile(moved, verifier, At("new-set.wav"), separate, Count, default);
        check("individual tune and mix measurements survive restart and moving an unchanged SID",
            master == 1 && one == 1 && two == 1);
        master = one = two = 0;
        moved.Clips.Single(c => c.Start == 0).Mid.Gain = 1.2;
        await MixExport.ToFile(moved, verifier, At("edited-set.wav"), separate, Count, default);
        check("only the edited tune and its master need measuring again", master > 1 && one > 1 && two == 1);
        await EngineChecks512.Check(check);
    }
}
