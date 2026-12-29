using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static class PlanChecks
{
    internal static void Run(Action<string, bool> check)
    {
        static Clip Tune(int index, int bpm = 120) => new()
        {
            Title = $"Tune {index}", File = $"synthetic-{index}.sid", Length = 240, Out = 240, Bpm = bpm, Song = 1, Key = "Am"
        };
        var settings = new AutoMixOptions(TargetSeconds: 3600);
        var list = Enumerable.Range(1, 24).Select(n => Tune(n)).ToList();
        string initial = new Mix { Setlist = list }.ToJson();
        var built = AutoMix.Plan(list, settings, null, 8, default).Clips;
        double heard = AutoMix.Duration(built);
        check($"24 tunes fill one hour including fades ({heard:F2} s)", Math.Abs(heard - 3600) <= 0.26
            && built.Count == 24 && built.All(c => c.Out <= 180 && c.Speed == 1));
        check("duration fitting leaves setlist trims, IDs and settings unchanged", new Mix { Setlist = list }.ToJson() == initial);
        list[0].MaxSeconds = 32;
        list[3].MaxSeconds = 0;
        var shorter = AutoMix.Build(list, settings with { TargetSeconds = 1800 }).Clips;
        check("a timed mix keeps explicit limits and a whole tune", shorter[0].Out <= 32 && shorter[3].Out == 240
            && Math.Abs(AutoMix.Duration(shorter) - 1800) < 10);
        var shortList = new List<Clip> { Tune(1), Tune(2) };
        var impossible = AutoMix.Build(shortList, settings);
        check("a target longer than the sources never stretches the tempo",
            impossible.Clips.All(c => c.Speed == 1 && c.Out <= 180) && AutoMix.Duration(impossible.Clips) < 3600);
        var prior = new Mix { Setlist = list, Clips = built, Options = settings };
        prior.Clips[4].Locked = true;
        var update = AutoMix.Plan(list, settings with { TargetSeconds = 2500 }, prior, 8, default);
        check("timed Update does not move or recut a locked tune",
            update.Clips[4].Locked && update.Clips[4].Start == prior.Clips[4].Start && update.Clips[4].Out == prior.Clips[4].Out);
        var restored = Mix.FromJson(prior.ToJson());
        check("target and smart options round-trip", restored.Options == settings &&
            Mix.FromJson(new Mix { Options = settings with { SmartTransitions = true } }.ToJson()).Options?.SmartTransitions == true);
        check("0.5.4 projects keep their automatic behaviour", Mix.FromJson("""{"Version":2,"Options":{"Bars":4}}""").Options is
            { TargetSeconds: 0, SmartTransitions: false, Bars: 4 });
        check("invalid duration options are rejected", !(settings with { TargetSeconds = -1 }).IsValid && !(settings with { TargetSeconds = 86401 }).IsValid);

        var clip = Tune(5);
        var preview = new BeatClick(clip, 0, 1);
        var loop = new PlaybackLoop(0, Player.SampleRate);
        float[] block = new float[2 * Player.SampleRate];
        preview.Add(loop, 0, block);
        check("the private metronome accents bar starts and is silent between beats",
            block.Take(2200).Max() > block.Skip(Player.SampleRate).Max() && block.Skip(2400).Take(12000).All(v => v == 0));
        float[] more = new float[2048];
        preview.Add(loop, Player.SampleRate - 128, more);
        check("the metronome wraps on the exact sample", more.Skip(256).SequenceEqual(block.Take(more.Length - 256)));
        var silent = new MixRenderer(Player.SampleRate);
        silent.Render(MixPlan.Empty, 0, more);
        check("normal rendered samples never contain a preview click", more.All(s => s == 0));
        check("grid overrides distinguish both content ID and song",
            SavedGrid.Key("abc", 1) != SavedGrid.Key("abc", 2) && SavedGrid.Key("abc", 2) != SavedGrid.Key("def", 2));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool cancelled = false;
        try { AutoMix.InBestOrder(list, settings, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        check("a cancelled order never returns a partial setlist", cancelled);
        foreach (int count in new[] { 25, 50, 100, 250 })
        {
            var set = Enumerable.Range(0, count).Select(i => Tune(i, 90 + i * 7 % 50)).ToList();
            set[3].Pinned = true;
            var options = new AutoMixOptions(SmartTransitions: true, MaxTempoPercent: 10);
            using var process = Process.GetCurrentProcess();
            var cpu = process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            var result = AutoMix.InBestOrder(set, options);
            var estimate = AutoMix.Estimate(result, options);
            clock.Stop();
            process.Refresh();
            check($"{count} tunes ordered and planned in {clock.Elapsed.TotalMilliseconds:F0} ms, CPU {(process.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms, process RSS {process.WorkingSet64 / 1048576} MiB",
                result.Count == count && result[3] == set[3] && result[0] == set[0] && result.Distinct().Count() == count
                && estimate.Transitions.Length == count - 1 && estimate.Seconds > 0);
        }
    }
}
