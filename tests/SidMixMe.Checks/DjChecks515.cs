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
        DjReviewChecks518.Run(check, profile, clips);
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
        check("audio finalists include distinct phrases and retain the actual winning cues",
            again.Where(c => c.FadeIn?.Dj != null).All(c =>
                c.FadeIn!.Dj is { Sections: >= 2, Previews: <= 5 } && c.FadeIn.Automatic?.MixIn == c.In));
        Console.WriteLine($"DJ style cache 5 tunes {expected} ratings {hits} hits cold {cold:F1} ms warm {warm:F1} ms saved {(1 - warm / cold) * 100:F1}%");
        check("cached DJ ratings preserve the chosen styles and tempo", expected > 0 && hits == expected &&
            first.Select(c => c.FadeIn?.Dj).SequenceEqual(again.Select(c => c.FadeIn?.Dj)));
        using var reopened = new StemService(C64Roms.None, Player.SampleRate);
        var fresh = await DjPreview.Prepare(reopened, list, null, default);
        var rebuilt = AutoMix.Build(list, options with { Preview = fresh }).Clips;
        check("a reopened engine chooses the same DJ finalists from persisted scores",
            fresh.Hits >= expected * 0.9 && first.Select(c => c.FadeIn?.Dj).SequenceEqual(rebuilt.Select(c => c.FadeIn?.Dj)));
        // These five entries deliberately share the same source and settings.
        // Compare both channels of every actual overlap, including loop joins.
        var sound = preview.Audio(list[0])!;
        var reloaded = fresh.Audio(list[0])!;
        var originalPlan = MixPlan.Create(new Mix { Clips = first }, _ => new(sound, false, true, 1, null));
        var storedPlan = MixPlan.Create(new Mix { Clips = rebuilt }, _ => new(reloaded, false, true, 1, null));
        var x = new MixRenderer(Player.SampleRate);
        var y = new MixRenderer(Player.SampleRate);
        var a = new float[8192];
        var b = new float[8192];
        bool equal = originalPlan.Length == storedPlan.Length, audible = false;
        long frames = (long)Math.Ceiling(originalPlan.Length * Player.SampleRate);
        for (long pos = 0; pos < frames && equal; pos += a.Length / 2)
        {
            x.Render(originalPlan, pos, a);
            y.Render(storedPlan, pos, b);
            equal = a.AsSpan().SequenceEqual(b);
            audible |= a.Any(sample => sample != 0);
        }
        check("cold and reopened DJ arrangements are PCM-identical", equal && audible);
        var source = new Mix { Clips = [list[0].Copy(), list[1].Copy()], Options = options };
        source.Clips[1].Start = 32;
        source.Clips[1].Lane = 1;
        string before = source.ToJson();
        var choices = DjReview.Choices(source, 0, 1, options.Blend with { Preview = preview });
        check("the editor offers three separately audible finalists ranked by actual stereo scoring",
            choices.Count == 3 && choices.All(c => c.Cost.HasValue && c.Choice.Previews > 0) &&
            choices.Select(c => c.Score).SequenceEqual(choices.Select(c => c.Score).OrderDescending()) &&
            choices.Select(c => c.Mix.ToJson()).Distinct().Count() == 3);
        if (choices.Count > 1 && choices.Max(c => c.Entry.From) - choices.Min(c => c.Entry.From) > 0.1)
            check("the comparison explains the differing entry cues",
                choices.All(c => c.Comparison(choices).Contains("intro")));
        if (choices.Count == 3)
        {
            var edit = choices[1];
            string start = edit.Mix.ToJson(), other = choices[0].Mix.ToJson();
            var bass = edit.Choice.BassAt;
            edit.Bass(bass < 0.5 ? 0.75 : 0.25, bars: true);
            check("moving bass changes both deck EQ curves and preserves the other finalist",
                edit.Choice.BassAt != bass && edit.Left.Bass.Curve.Points.Count > 0 &&
                edit.Right.Bass.Curve.Points.Count > 0 && choices[0].Mix.ToJson() == other);
            var events = edit.Events();
            var swap = events.FirstOrDefault(e => e.What == "Bass swap");
            var isolated = swap == null ? null : edit.Isolated(swap);
            check("edited DJ events follow the current bass and isolate one oscillator per deck",
                swap != null && swap.Fraction == edit.Choice.BassAt &&
                events.Any(e => e.What == "Lead enters") && events.Any(e => e.What == "First repeat") &&
                isolated != null && isolated.Clips.All(c => c.Tracks.Count(t => t.Solo) == 1) &&
                !edit.Mix.Clips.Any(c => c.Tracks.Any(t => t.Solo)));
            var changed = edit.Mix.ToJson();
            var grades = edit.Evaluate();
            var cost = await edit.EvaluateAudio(stems, default);
            check("re-evaluation uses the retained generated take and the edited stereo mix without applying either",
                cost.HasValue && cost.Value.Generated == edit.Cost && cost.Value.Draft ==
                    preview.Rate(edit.Left, edit.Right, sound, sound, edit.Choice.BassAt!.Value, edit.Beats / 4, default, edit.Choice.BreakBeats) &&
                grades.Draft.Overall is >= 0 and <= 100 && changed == edit.Mix.ToJson());
            edit.ResetBass();
            check("resetting a bass move is exact", start == edit.Mix.ToJson());
            check("resetting the bass restores the generated score card", edit.Evaluate() == (grades.Generated, grades.Generated));
            int track = edit.Left.Tracks.FindIndex(t => t.Loop?.Dj == true);
            check("a measured finalist has a loop to edit", track >= 0);
            if (track >= 0)
            {
                edit.Adjust(track, DjHandle.Start, 0);
                edit.Length(track, 2);
                edit.Adjust(track, DjHandle.Release, 1);
                var loop = edit.Left.Tracks[track].Loop!;
                edit.Mute(false, track, true);
                check("the snapped loop stays inside the phrase and voice mutes are preview-only",
                    Math.Abs(loop.From - edit.Exit.From) < 1e-6 && Math.Abs(edit.Position(loop.To) * edit.Beats - 2) < 1e-6 &&
                    Math.Abs(loop.Until - edit.Exit.To) < 1e-6 && !edit.Left.Tracks[track].Mute &&
                    edit.Preview().Clips[0].Tracks[track].Mute && !Mix.FromJson(edit.Mix.ToJson()).Clips[0].Tracks[track].Mute);
                edit.ResetLoop(track);
                check("resetting an individual loop restores the exact generated clip", start == edit.Mix.ToJson());
            }
            await DjInspectionChecks.Run(check, choices, stems);
        }
        check("auditioning all three options is a private edit", source.ToJson() == before);
    }
}
