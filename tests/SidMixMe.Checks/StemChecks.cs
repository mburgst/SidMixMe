using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class StemChecks
{
    public static async Task Run(Action<string, bool> check, string folder)
    {
        Priority(check);
        PlaybackChecks56.Run(check);
        Pruning(check, Path.Combine(folder, "eviction"));
        string file = Path.Combine(folder, "queue.sid");
        File.WriteAllBytes(file, MixChecks.Tune(beat: false));
        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var mix = new Mix();
        for (int i = 0; i < 5; i++)
            mix.Clips.Add(new Clip
            {
                File = file, Song = 1, Length = 0.25 + i * 0.02, Out = 0.25, Start = 10 * i,
                Tracks = [new Track(), new Track(), new Track(), new Track()]
            });
        Clip[] clips = [.. mix.Clips];
        Clip offscreen = await WaveChecks510.Run(check, folder, clips[0], timeout.Token);
        mix.Clips.Add(clips[0].Copy());
        mix.Clips[^1].Start = 50;
        stems.Prioritize(20.1, 0, 15);
        check("a status query starts no work", stems.Inspect(clips[0]).Sound is null && stems.Status.Total == 0);

        // Hold both workers at their first live preview, before any file is saved.
        using var release = new ManualResetEventSlim();
        void Hold() => release.Wait(timeout.Token);
        stems.Changed += Hold;
        Task<ClipSound[]> export;
        try
        {
            stems.Keep(mix.Clips);
            MixPlan.Create(mix, stems, preview: true);
            while (clips.Count(c => stems.Inspect(c).Sound is { IsLive: true }) < 2)
                await Task.Delay(10, timeout.Token);
            check("two workers take the playing and next tunes first, split clips share a job",
                stems.Status is { Total: 5, Running: 2, Queued: 3 } &&
                stems.Inspect(clips[2]).Sound is { IsLive: true } && stems.Inspect(clips[3]).Sound is { IsLive: true });
            check("timeline inspection reads the prepared original without a new job",
                stems.InspectTimeline(clips[2], out var original).Sound == original && original is not null && stems.Status.Total == 5);
            export = stems.FinalSounds(mix.Clips, null, timeout.Token);
            stems.Keep([]);
            check("timeline edits cannot cancel jobs used by export", stems.Status.Total == 5);
            await WaveChecks510.Scroll(check, stems, offscreen, timeout.Token);
        }
        finally
        {
            stems.Changed -= Hold;
            release.Set();
        }
        ClipSound[] sounds = await export;
        check("the exported sounds are complete and the old jobs can be forgotten",
            sounds.All(s => s.IsFinal && s.Sound is { IsLive: false }) && stems.Status.Total == 0);
        MixPlan plan = MixPlan.FromSounds(mix, sounds);
        var waves = sounds[0].Sound!;
        check("cached waveform levels reproduce all partial-block peak ranges",
            Enumerable.Range(0, waves.Peaks[0].Length).All(from =>
                waves.RangePeak(0, from, waves.Peaks[0].Length) == waves.Peaks[0].Skip(from).Max()));
        var block = new float[1024];
        new MixRenderer(Player.SampleRate).Render(plan, 1000, block);
        check("a plan still reads its mapped samples after eviction", block.Any(v => Math.Abs(v) > 0.001));

        SidRecording recording = await stems.Record(file, 1, 1);
        long bytes = stems.Status.RecordingBytes;
        stems.Keep([]);
        check("obsolete recordings leave the RAM cache", bytes > 0 && stems.Status.RecordingBytes == 0);
        using var small = new StemService(C64Roms.None, Player.SampleRate) { RecordingBudget = recording.Writes.LongLength * 16 };
        SidRecording first = await small.Record(file, 1, 1);
        SidRecording last = await small.Record(file, 1, 2);
        check("the recording budget retains the latest writes and evicts the oldest",
            small.Status.RecordingBytes <= small.RecordingBudget &&
            ReferenceEquals(last, await small.Record(file, 1, 2)) && !ReferenceEquals(first, await small.Record(file, 1, 1)));
        await EngineChecks58.Run(check, Path.Combine(folder, "registers"));
    }

    private static void Priority(Action<string, bool> check)
    {
        var focus = new RenderPriority { Position = 12, VisibleFrom = 30, VisibleTo = 40, Audition = "listen", Song = 2 };
        RenderSlot[] slots =
        [
            new(0, 5, "old", 1, true), new(29, 34, "visible", 1, true),
            new(50, 60, "listen", 2, true), new(20, 25, "next", 1, true),
            new(10, 15, "playing", 1, true), new(13, 16, "muted", 1, false)
        ];
        string[] Order() => [.. slots.OrderBy(s => focus.Of(s, focus.NextStart(slots))).Select(s => s.File)];
        check("priority follows playback, next start, audition, visible range and remaining clips",
            Order().Take(4).SequenceEqual(["playing", "next", "listen", "visible"]));
        focus.Position = 32;
        check("a seek changes the next choice without rebuilding the queue",
            Order().Take(2).SequenceEqual(["visible", "listen"]));
    }

    private static void Pruning(Action<string, bool> check, string folder)
    {
        Directory.CreateDirectory(folder);
        string Entry(string name, int order)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, new byte[32]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(order));
            return path;
        }
        string active = Entry("active.stems", -3), oldest = Entry("old.stems", -2), recent = Entry("new.stems", -1);
        string other = Entry("unrelated.txt", -4);
        long left = StemCache.Prune(folder, 64, key => key == "active");
        check("disk pruning skips active jobs, removes the oldest eligible file and leaves other data alone",
            left == 64 && File.Exists(active) && !File.Exists(oldest) && File.Exists(recent) && File.Exists(other));
    }
}
