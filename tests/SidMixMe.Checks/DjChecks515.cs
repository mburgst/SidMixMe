using System.Diagnostics;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

internal static class DjChecks515
{
    internal static Clip Pulse(string file, string title)
    {
        const int length = 32;
        var roles = new VoiceRoles(1, 2, 3);
        var cells = new DjCell[3 * length / 2];
        for (int i = 0; i < length / 2; i++)
        {
            cells[3 * i] = new(0x1111, 0, 1, 36) { BeatNotes = 1 | (1UL << 12) | (1UL << 24) | (1UL << 36) };
            cells[3 * i + 1] = new(0x1111, 0x4444, 0, 0);
            cells[3 * i + 2] = new(0x1111, 0, 1, 66) { BeatNotes = cells[3 * i].BeatNotes };
        }
        var grid = new DjPatterns(3, cells, [.. Enumerable.Repeat((byte)100, length / 2)]) { MeasuredBeats = true };
        return new()
        {
            File = file, Title = title, Song = 1, Bpm = 120, Length = length, Out = length, Key = "Am",
            Tracks = [new(), new(), new(), new()],
            Analysis = new TuneAnalysis(120, 0, "Am", 0)
            {
                Roles = roles, MusicEnd = length, Confidence = 1, Patterns = grid,
                Sections = new([new TuneSection(0, length, 120, 0, 1, roles) { Energy = 0.8, Key = "Am" }])
            }
        };
    }

    internal static void Plan(Action<string, bool> check)
    {
        AutoMixOptions profile = new(Bars: 8, DjMix: true);
        Clip[] clips = [.. Enumerable.Range(0, 8).Select(i => Pulse("pulse.sid", "Pulse " + i))];
        var classic = DjMix.Sequence(clips, (profile with { Mode = DjMode.Classic }).Blend);
        var creative = DjMix.Sequence(clips, (profile with { Mode = DjMode.Creative }).Blend);
        check("eight-clip DJ planning varies techniques with project mode", classic.Count == 7 &&
            creative.Values.Distinct().Count() >= 2 && !classic.Values.SequenceEqual(creative.Values));
        var calm = DjMix.Sequence(clips, (profile with { Energy = new(0, 0, 0, 0, 0) }).Blend);
        var party = DjMix.Sequence(clips, (profile with { Energy = new(100, 100, 100, 100, 100) }).Blend);
        check("future energy targets affect the route", !calm.Values.SequenceEqual(party.Values));
        foreach (var style in DjMix.Styles)
        {
            var a = clips[0].Copy();
            var b = clips[1].Copy();
            b.Start = 32;
            var mix = new Mix { Clips = [a, b], Options = profile with { Mode = DjMode.Creative } };
            string? drawn = Blend.Edit(mix, a, b, null, profile.Blend with { Style = style });
            var saved = Mix.FromJson(mix.ToJson());
            check("manual DJ style and project mode persist · " + style, drawn != null &&
                saved.Clips[1].FadeIn?.Dj?.Style == style && saved.Options?.Mode == DjMode.Creative);
            b.LockTransition = true;
            check("DJ style respects a lock · " + style, Blend.Edit(mix, a, b, null, profile.Blend) == null);
        }
        var pair = clips[..2];
        var approved = new Mix { Clips = AutoMix.Plan(pair, profile, null, 2, default).Clips, Options = profile };
        var handover = Blend.Transitions(approved).Single();
        TransitionReview.Set(approved, handover, true);
        var alternate = profile with { Mode = DjMode.Creative, Bars = 4 };
        var updated = AutoMix.Plan(pair, alternate, approved, 2, default).Clips;
        check("update preserves a previously reviewed DJ handover between the same sources",
            handover.To.FadeIn?.Dj != null && updated[1].FadeIn?.Automatic == handover.To.FadeIn?.Automatic &&
            updated[1].FadeIn?.Dj == handover.To.FadeIn?.Dj);
        var same = clips[0].Copy();
        same.Id = Guid.NewGuid().ToString();
        string Key(Clip c) => DjAuditionCache.Key(c, clips[1], "first", "second", 0.5, 8);
        var original = Key(clips[0]);
        bool identical = Key(same) == original;
        same.Tracks[0].Volume.Add(10, 0.5);
        check("DJ audition key ignores generated IDs but tracks curve and source changes",
            identical && Key(same) != original && original != DjAuditionCache.Key(clips[0], clips[1], "changed", "second", 0.5, 8));
        var cache = new DjAuditionCache();
        int calls = 0;
        var results = new double[8];
        Parallel.For(0, results.Length, i => results[i] = cache.Measure(original, () =>
        {
            Interlocked.Increment(ref calls);
            return 0.75;
        }, default));
        check("parallel DJ requests share one measurement", calls == 1 && results.All(x => x == 0.75));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { cache.Measure(original, () => 1, cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        try { cache.Measure("retry", () => throw new InvalidDataException(), default); }
        catch (InvalidDataException) { }
        check("cancellation stops warm requests and a failed audition remains retryable",
            stopped && cache.Measure("retry", () => 0.6, default) == 0.6);
        check("background I/O failures use pair fallback without swallowing cancellation",
            DjPreview.Recoverable(new InvalidOperationException("render", new IOException())) &&
            !DjPreview.Recoverable(new InvalidOperationException("render", new OperationCanceledException())));
    }

    internal static async Task Audio(Action<string, bool> check, string folder)
    {
        string file = Path.Combine(folder, "dj-515.sid"), missing = Path.Combine(folder, "dj-unavailable-515.sid");
        File.WriteAllBytes(file, MixChecks.Tune(true));
        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        var clips = Enumerable.Range(0, 100).Select(i => Pulse(i == 50 ? missing : file, "Preview " + i)).ToArray();
        var preview = await DjPreview.Prepare(stems, clips, null, default);
        int ready = clips.Zip(clips.Skip(1)).Count(p => preview.Audio(p.First) != null && preview.Audio(p.Second) != null);
        check("one missing SID leaves 97 of 99 DJ pairs available for audio scoring",
            ready == 97 && preview.Failures == 1 && preview.Failed(clips[50]));
        var options = new AutoMixOptions(Bars: 8, DjMix: true) { Preview = preview };
        var without = AutoMix.Build(clips[49..52], options).Clips;
        check("only the two affected handovers report a fallback",
            without.Count(c => c.FadeIn?.Dj is { MissingAudio: true, Previews: 0 }) == 2);
        File.Copy(file, missing);
        var retry = await DjPreview.Prepare(stems, [clips[50]], null, default);
        check("retry one repaired song without rerendering a playlist", retry.Failures == 0 && retry.Audio(clips[50]) != null);
        var list = clips[..5];
        var watch = Stopwatch.StartNew();
        var first = AutoMix.Build(list, options).Clips;
        double cold = watch.Elapsed.TotalMilliseconds;
        int previous = preview.Hits;
        watch.Restart();
        var again = AutoMix.Build(list, options).Clips;
        double warm = watch.Elapsed.TotalMilliseconds;
        int hits = preview.Hits - previous;
        int expected = again.Sum(c => c.FadeIn?.Dj?.Previews ?? 0);
        Console.WriteLine($"DJ style cache 5 tunes {expected} ratings {hits} hits cold {cold:F1} ms warm {warm:F1} ms saved {(1 - warm / cold) * 100:F1}%");
        check("cached DJ ratings preserve the chosen styles and tempo", expected > 0 && hits == expected &&
            first.Select(c => c.FadeIn?.Dj).SequenceEqual(again.Select(c => c.FadeIn?.Dj)));
    }
}
