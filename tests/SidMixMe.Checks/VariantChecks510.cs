using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Gui;
using SidMixMe.Library;
using SidMixMe.Mixing;

internal static class VariantChecks510
{
    public static void Run(Action<string, bool> check, string folder)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "variants")).FullName;
        Snapshots(check);
        SetlistChecks515.Run(check, root);
        Files(check, root);
        Transfers(check, root);
        Comparison512(check);
        Batch512(check, root);
        Document(check, root);
    }

    private static Clip Tune(string file) => new()
    {
        Title = Path.GetFileNameWithoutExtension(file), File = file, Song = 1, Length = 2, Out = 2,
        Tracks = [new(), new(), new(), new()], Bpm = 120, GridByHand = true
    };

    private static Mix Arrangement(string file, string extra)
    {
        Clip clip = Tune(file), source = Tune(file);
        clip.SourceId = source.Id;
        clip.Tracks[0].Volume.Add(0.5, 0.6);
        clip.Cues.Add(0.25);
        var mix = new Mix
        {
            Clips = [clip], Setlist = [source, Tune(extra)], Gain = 0.7,
            Options = new(Bars: 4, MedianTempo: true), Range = new(0.25, 1.75),
            Markers = [new(0.75, "Break", 3, MarkerAnchor.At(clip, 0.75))],
            ReviewedTransitions = new() { [clip.Id] = "review" }
        };
        mix.AppliedSetlist = SetlistState.Capture(mix);
        return mix;
    }

    private static void Snapshots(Action<string, bool> check)
    {
        Mix mix = Arrangement("one.sid", "two.sid");
        string first = mix.ToJson();
        mix.StoreVariant("  Early  ");
        mix.Clips[0].Tracks[0].Volume.Points.Clear();
        mix.Clips[0].Cues.Clear();
        mix.Setlist[1].Pinned = true;
        mix.AppliedSetlist!.Choices.Clear();
        mix.ReviewedTransitions!.Clear();
        mix.Markers.Clear();
        mix.Range = null;
        mix.StoreVariant("Late");
        var items = mix.Variants!;
        check("variant snapshots preserve clip identities, curves, source links, markers and independent setlist settings",
            items.Count == 2 && items[0].Name == "Early" && items[0].State.ToJson() == first &&
            items[1].State.ToJson() == mix.WorkingCopy().ToJson() && items.All(v => v.State.Variants is null));
        bool Refused(string name)
        {
            try { mix.StoreVariant(name); }
            catch (ArgumentException) { return true; }
            return false;
        }
        check("blank, long and duplicate variant names leave the saved arrangements untouched",
            Refused("  ") && Refused(new string('x', 65)) && Refused(" eArLy ") && items.Count == 2 && items[0].State.ToJson() == first);
        mix.Gain = 0.5;
        mix.StoreVariant("LATE", replace: true);
        check("replace updates only the chosen variant in place and the JSON round trip stays flat",
            items.Count == 2 && items[1].State.Gain == 0.5 && items[0].State.ToJson() == first &&
            Mix.FromJson(mix.ToJson()).ToJson() == mix.ToJson());

        static bool Invalid(params MixVariant[] variants)
        {
            try { Mix.FromJson(new Mix { Variants = [.. variants] }.ToJson()); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        Mix broken = mix.WorkingCopy();
        broken.Clips[0].Out = 0;
        check("loading validates the names, depth and contents of every variant",
            Invalid(new MixVariant("Nested", mix)) && Invalid(items[0], new("early", new Mix())) &&
            Invalid(new MixVariant(" ", new Mix())) && Invalid(items[0], new("Damaged", broken)));
        check("variant export profiles reject unusable formats, levels and years",
            Invalid(items[0] with { Profile = new(".foo", new()) }) &&
            Invalid(items[0] with { Profile = new(".wav", new(TargetLufs: -3)) }) &&
            Invalid(items[0] with { Profile = new(".flac", new(Tags: new("title", Year: "year"))) }));
    }

    private static void Files(Action<string, bool> check, string root)
    {
        string Sid(string name, byte[] bytes)
        {
            string path = Path.GetFullPath(Path.Combine(root, name));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            return path;
        }
        const string relative = "MUSICIANS/V/Variant/Only.sid";
        Clip repeated = new() { Length = 20, Out = 28, Loop = new(1, 5, 3) };
        Clip shorter = new() { Length = 20, Out = 24, Loop = new(1, 5, 2) };
        Clip plain = new() { Length = 20, Out = 20 };
        check("variant comparison maps the same note through changed loop counts",
            MixVariant.Position(repeated, 10, shorter) == 6 && MixVariant.Position(repeated, 15, plain) == 7 &&
            MixVariant.Position(plain, 7, repeated) == 15 && MixVariant.Position(repeated, 10, repeated) == 10);
        string hvsc = Path.Combine(root, "C64Music");
        string collected = Sid("C64Music/" + relative, MixChecks.Tune(beat: true));
        string personal = Sid("earlier/Same.sid", MixChecks.Tune(beat: true, frames: 28));
        string current = Sid("current/Same.sid", MixChecks.Tune(beat: false));
        var mix = Arrangement(collected, personal);
        mix.StoreVariant("Earlier");
        mix = new Mix { Clips = [Tune(current)], Variants = mix.Variants };
        string before = mix.ToJson(), path = Path.Combine(root, "mix.sidmix");
        MixFile.Save(path, mix, hvsc);
        Mix stored = Mix.FromJson(File.ReadAllText(path)), loaded = MixFile.Load(path, hvsc);
        Mix earlier = stored.Variants!.Single().State;
        check("variant-only HVSC paths are relative and personal paths have their own fingerprints",
            earlier.Clips[0].File == MixFile.Prefix + "/" + relative && earlier.Setlist[1].File == personal &&
            stored.ProjectTunes.All(c => c.Md5?.Length == 32) &&
            loaded.ProjectTunes.All(c => c.Md5 == MixFile.Md5Of(c.File)) && mix.ToJson() == before);
        Mix comparison = Mix.FromJson(loaded.ToJson());
        foreach (Clip clip in comparison.ProjectTunes) clip.Md5 = null;
        check("the full working state and all saved variants survive a .sidmix round trip", comparison.ToJson() == before);

        string package = Path.Combine(root, "portable.7z");
        ProjectPackage.Export(package, loaded, hvsc);
        string unpacked = ProjectPackage.Import(package), home = Path.GetDirectoryName(unpacked)!;
        Mix portable = MixFile.Load(unpacked, null);
        check("7z includes tunes found only in variants, deduplicates shared sources and separates same-name personal files",
            Directory.GetFiles(home, "*.sid", SearchOption.AllDirectories).Length == 3 &&
            portable.Variants is [{ Name: "Earlier" }] && portable.ProjectTunes.Count() == 4 &&
            portable.ProjectTunes.Zip(loaded.ProjectTunes).All(pair =>
                pair.First.Id == pair.Second.Id && pair.First.File.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                File.ReadAllBytes(pair.First.File).AsSpan().SequenceEqual(File.ReadAllBytes(pair.Second.File))));

        Mix conflict = Mix.FromJson(loaded.ToJson());
        conflict.Variants![0].State.Setlist[0].Md5 = MixFile.Md5Of(current);
        bool blocked = false;
        string wrong = Path.Combine(root, "conflict.7z");
        try { ProjectPackage.Export(wrong, conflict, hvsc); }
        catch (InvalidDataException) { blocked = true; }
        check("a variant cannot silently replace a SID with different content at a shared path",
            blocked && !File.Exists(wrong));

        string moved = Path.Combine(root, "moved.sid");
        File.Move(collected, moved);
        var problems = ProjectRepair.Inspect(loaded);
        ProjectRepair.Search(problems, [root]);
        ProjectRepair.Prepare(problems, loaded)();
        var repaired = loaded.Variants!.Single().State;
        check("repair finds a missing variant-only SID once and updates its timeline and setlist together",
            problems.Count == 1 && repaired.Clips[0].File == repaired.Setlist[0].File &&
            MixFile.Md5Of(repaired.Clips[0].File) == MixFile.Md5Of(moved) && loaded.Clips[0].File == current &&
            ProjectRepair.Inspect(loaded).Count == 0);
    }

    private static void Transfers(Action<string, bool> check, string root)
    {
        Clip a = Tune(Path.Combine(root, "early.sid")), b = Tune(Path.Combine(root, "late.sid"));
        File.WriteAllBytes(a.File, MixChecks.Tune(beat: true));
        File.WriteAllBytes(b.File, MixChecks.Tune(beat: false));
        a.Length = a.Out = b.Length = b.Out = 48;
        b.Start = 48;
        var current = new Mix { Clips = [a, b], QuickMix = true };
        current.StoreVariant("Set/A");
        var other = current.WorkingCopy();
        var recipe = new TransitionSettings(4, TransitionShape.Smooth, TransitionTempo.Keep, false);
        Blend.Edit(other, other.Clips[0], other.Clips[1], recipe);
        other.Clips[1].Bpm = 119;
        current.Variants!.Add(new("Set:A", other));
        var delta = VariantComparison.Between(current, other);
        check("comparison resolves shared neighbours, different transitions and tempos",
            delta is { Added: 0, Removed: 0, TempoChanges: 1, DifferentEdges: 1, Choices.Length: 1 });
        b.LockTransition = true;
        check("a pair locked after comparison cannot receive a transition", delta.Choices.Single().Apply(current) == null);
        b.LockTransition = false;
        check("transferring one transition preserves the current grid and does not change the stored mix",
            delta.Choices.Single().Apply(current) != null && b.Transition == recipe && b.Bpm == 120 &&
            current.Variants[0].State.Clips[1].Transition == null && current.Variants[0].State.QuickMix);
        string before = current.ToJson();
        string existing = Path.Combine(root, "SidMixMe - Set_A.wav");
        File.WriteAllText(existing, "keep");
        using var document = new MixDocument(new Settings());
        using var queue = new SidMixMe.Audio.AudioExportQueue(document.Stems);
        var batch = queue.PlanVariants([.. current.Variants.Select(v => VariantDestination.InFolder(v, root, ".wav"))]);
        var jobs = queue.QueueVariants(batch, paused: true);
        check("variant exports get two unique, non-replacing destinations without a working mix swap",
            jobs.Count == 2 && jobs[0].Path != jobs[1].Path && jobs.All(j => Path.GetDirectoryName(j.Path) == root &&
            j.Path != existing) && File.ReadAllText(existing) == "keep" && before == current.ToJson());
        queue.CancelAll().GetAwaiter().GetResult();
    }

    private static void Comparison512(Action<string, bool> check)
    {
        var current = new Mix();
        for (int i = 0; i < 1000; i++)
        {
            Clip c = Tune($"source-{i % 5}.sid");
            c.Start = i * 2;
            c.SourceId = $"source-{i}";
            current.Clips.Add(c);
        }
        var variant = current.WorkingCopy();
        var copy = variant.Clips[0].Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.SourceId = null;
        variant.Clips.Insert(0, copy);
        variant.Clips[78].Id = Guid.NewGuid().ToString("N");
        variant.Clips[78].Bpm = 112;
        variant.Clips[314].Tracks[2].Volume.Add(1, 0.4);
        variant.Clips[314].Tracks[1].Solo = true;
        variant.Clips[315].Filter = 0.5;
        variant.Clips[316].Mid.Curve.Add(1, 0.3);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var delta = VariantComparison.Between(current, variant);
        timer.Stop();
        check($"1,000 clips with repeated tunes: exact IDs precede source matches ({timer.Elapsed.TotalMilliseconds:N1} ms)",
            delta is { Added: 1, Removed: 0, Moved: 0, Ambiguous: 0, TempoChanges: 1,
                VoiceChanges: 1, AutomationChanges: 2, EffectChanges: 2, DifferentEdges: 1 } &&
            delta.Details.Any(s => s.Contains("SID 1 V3")) && timer.Elapsed < TimeSpan.FromSeconds(5));
        variant.Clips.RemoveAt(0);
        variant.Clips[0].Start = 21;
        check("one move does not count every shifted neighbour as another move",
            VariantComparison.Between(current, variant).Moved == 1);

        var repeated = new Mix { Clips = [Tune("copy.sid"), Tune("copy.sid")] };
        repeated.Clips[1].Start = 2;
        repeated.Clips[1].Transition = new(4, TransitionShape.Smooth, TransitionTempo.Keep, false);
        var other = repeated.WorkingCopy();
        foreach (Clip clip in other.Clips) clip.Id = Guid.NewGuid().ToString("N");
        check("unidentified duplicates retain counts but cannot receive uncertain transfers",
            VariantComparison.Between(repeated, other) is { Ambiguous: 2, Added: 0, Removed: 0, Choices.Length: 0 });
        Clip layer = Tune("insert.sid");
        layer.Lane = 2;
        layer.Start = 0.5;
        layer.Sample = new(repeated.Clips[0].Id, 1, 0.5, 1.5);
        repeated.Clips.Add(layer);
        other = Mix.FromJson(repeated.ToJson());
        check("a JSON round trip with DJ inserts preserves deck transitions without phantom edits",
            VariantComparison.Between(repeated, other) is { Details.Length: 0, Choices.Length: 1 });
        other.Clips[2].Sample = layer.Sample with { Layer = true };
        check("a layer change is reported separately from the deck pair",
            VariantComparison.Between(repeated, other) is { SampleChanges: 1, Added: 0, Removed: 0, DifferentEdges: 0, Choices.Length: 1 });
    }

    private static void Batch512(Action<string, bool> check, string root)
    {
        using var document = new MixDocument(new Settings());
        string folder = Directory.CreateDirectory(Path.Combine(root, "profiles")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(folder, "custom")).FullName;
        string journal = Path.Combine(folder, "queue.json");
        var mix = new Mix { Clips = [Tune(Path.Combine(root, "early.sid"))] };
        ResumeSpace513(check, document.Stems, folder, mix);
        SnapshotJournal514(check, document.Stems, folder, mix.Clips[0].File);
        var settings = new VariantProfile(".flac", new(new("Set", "Artist", "Album", "2026"), Cue: true,
            Tracklist: true, Additional: AudioFormats.Mp3, TargetLufs: -16, Report: true));
        for (int i = 1; i <= 20; i++) mix.StoreVariant($"Set {i}");
        mix.Variants![0] = mix.Variants[0] with { Profile = settings };
        mix.StoreVariant("Set 1", replace: true);
        var versions = Mix.FromJson(mix.ToJson()).Variants!;
        check("individual export profiles survive replacement and project reload without output directories",
            versions[0].Profile == settings && versions.Skip(1).All(v => v.Profile is null) &&
            !mix.ToJson().Contains("custom"));
        var destinations = versions.Select(v => VariantDestination.InFolder(v, folder, ".wav")).ToArray();
        destinations[1] = destinations[1] with { Path = Path.Combine(second, "Chosen.wav") };
        string priority = Path.Combine(folder, "priority.json");
        double room = 1 + destinations[1].Profile.Options.TotalMiB(mix, ".wav") * 1.5;
        double? Probe(string path, out string rootName) { rootName = "Test"; return room; }
        using (var queue = new AudioExportQueue(document.Stems, priority) { Available = Probe })
        {
            var a = queue.PlanVariants([destinations[1]]);
            var b = queue.PlanVariants([destinations[2]]);
            var held = queue.QueueVariants(a, paused: true).Single();
            bool noSpace = false;
            try { queue.QueueVariants(b, paused: true); }
            catch (IOException) { noSpace = true; }
            check("two batches fitting separately are blocked together on the same volume",
                a.Issues.Length == 0 && b.Issues.Length == 0 && noSpace && queue.Jobs.Count == 1 &&
                queue.PlanVariants([destinations[2]]).Issues.Any(i => i.Contains("queued")));
            room = 5000;
            var waiting = queue.QueueVariants(queue.PlanVariants([.. destinations.Skip(2).Take(3)]), paused: true);
            SpinWait.SpinUntil(() => !queue.CanMove(held, 1), TimeSpan.FromSeconds(5));
            check("priority changes preserve the renderer owner and individual task handles",
                queue.MoveWaiting(waiting[2], int.MinValue) && queue.MoveWaiting(waiting[0], 1)
                && queue.Jobs.SequenceEqual([held, waiting[2], waiting[1], waiting[0]]) && !held.Completion.IsCompleted
                && queue.RemainingWork().TotalSeconds > b.Seconds);
            CopyJournal(priority, priority + ".restart");
        }
        using (var queue = new AudioExportQueue(document.Stems, priority + ".restart"))
        {
            check("recovery retains priority without starting any job",
                queue.Jobs.Select(j => j.Path).SequenceEqual(new[] { 1, 4, 3, 2 }.Select(i => destinations[i].Path)) &&
                queue.Jobs.All(j => j.Status.State == ExportState.Interrupted));
        }
        string cue = Path.ChangeExtension(destinations[0].Path, ".cue");
        File.WriteAllText(cue, "preserve");
        string crash = Path.Combine(folder, "restart.json");
        using (var queue = new AudioExportQueue(document.Stems, journal))
        {
            var batch = queue.PlanVariants(destinations);
            check("batch review includes all formats, sidecars, volumes, conflict resolution and estimated time",
                batch is { Issues.Length: 0, Conflicts: 1, Volumes.Length: > 0, SizeMiB: > 0, Seconds: > 0 } &&
                batch.Items[0].Outputs.Count() == 5 && batch.Items[0].Renamed && batch.Items[1].Path == destinations[1].Path);
            string late = Path.ChangeExtension(batch.Items[0].Path, ".mp3");
            File.WriteAllText(late, "created during review");
            bool refused = false;
            try { queue.QueueVariants(batch, paused: true); }
            catch (IOException) { refused = true; }
            check("a new secondary-format conflict cancels the entire admission before any writes",
                refused && queue.Jobs.Count == 0 && queue.JournalWrites == 0 && File.ReadAllText(late) == "created during review");
            batch = queue.PlanVariants(destinations);
            var jobs = queue.QueueVariants(batch, paused: true);
            check("20 frozen variants are admitted with one journal write and no partial replacement",
                jobs.Count == 20 && queue.JournalWrites == 1 && jobs.All(j => j.Status.State == ExportState.Paused)
                && File.ReadAllText(cue) == "preserve");
            // Emulate a crash after the index commit and before shutdown.
            CopyJournal(journal, crash);
        }
        using (var queue = new AudioExportQueue(document.Stems, crash))
        {
            check("restart recovers the complete 20-variant batch in order with frozen settings",
                queue.Jobs.Count == 20 && queue.Jobs.All(j => j.Status.State == ExportState.Interrupted) &&
                queue.Jobs[0].Options == settings.Options && queue.Jobs[1].Path == destinations[1].Path &&
                queue.Jobs.Select(j => j.Snapshot).SequenceEqual(versions.Select(v => v.State.ToJson())));
            string reserved = Path.ChangeExtension(queue.Jobs[0].Path, ".mp3");
            var next = queue.PlanVariants([destinations[1] with { Path = reserved, Profile = new(".mp3", new()) }]);
            check("interrupted secondary outputs reserve names before retry",
                next.Conflicts == 1 && next.Items[0].Path != reserved);
            bool refused = false;
            try { queue.Enqueue(reserved, mix.WorkingCopy().ToJson(), new(), paused: true); }
            catch (IOException) { refused = true; }
            var restored = queue.RestoreInterrupted(paused: true);
            check("single jobs honour reservations and Restore all performs one atomic journal update",
                refused && queue.JournalWrites == 1 && restored.Count == 20 && restored.All(j => j.Status.State == ExportState.Paused));
            foreach (var job in restored) job.Resume();
            Task.WhenAll(restored.Select(j => j.Completion)).WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
            if (restored.FirstOrDefault(j => j.Status.State != ExportState.Complete) is { } failed)
                throw new InvalidOperationException(failed.Status.Error ?? "Variant export did not finish.");
            check("all 20 restored synthetic exports pass output verification",
                restored.All(j => j.VerifyOutputHashes() is null));
            check("restored exports preserve tags, formats, sidecars and existing files",
                restored[0].Outputs?.Count == 5 &&
                File.ReadAllText(Path.ChangeExtension(restored[0].Path, ".cue")).Contains("PERFORMER \"Artist\"") &&
                File.ReadAllText(cue) == "preserve");
            check("restored jobs first rendered after restart contribute complete timing samples",
                queue.PlanVariants(destinations).Measured);
        }
        string blocked = Path.Combine(folder, "blocked.json");
        using (var queue = new AudioExportQueue(document.Stems, blocked))
        {
            var batch = queue.PlanVariants(destinations);
            Directory.CreateDirectory(blocked);
            bool refused = false;
            try { queue.QueueVariants(batch, paused: true); }
            catch (IOException) { refused = true; }
            check("failed atomic journal replacement leaves no admitted jobs or temporary files",
                refused && queue.Jobs.Count == 0 && !queue.Active &&
                !Directory.Exists(blocked + ".mixes") && !Directory.EnumerateFiles(folder, "*.tmp").Any());
        }
    }

    private static void CopyJournal(string path, string copy)
    {
        File.Copy(path, copy);
        string folder = Directory.CreateDirectory(copy + ".mixes").FullName;
        foreach (string source in Directory.EnumerateFiles(path + ".mixes"))
            File.Copy(source, Path.Combine(folder, Path.GetFileName(source)));
    }

    private static void SnapshotJournal514(Action<string, bool> check, StemService stems, string folder, string sid)
    {
        string journal = Path.Combine(folder, "stress.json");
        var state = new Mix { Clips = [.. Enumerable.Range(0, 1000).Select(i =>
        {
            Clip c = Tune(sid);
            c.Start = i * 2;
            return c;
        })] };
        string common = state.ToJson();
        state.Clips[0].Gain = 0.75;
        string unique = state.ToJson();
        double? Probe(string _, out string volume) { volume = "Virtual"; return 100000; }
        var profile = new VariantProfile(".wav", new());
        // The worker owns paused job zero. Fifty other jobs remain movable.
        string duplicate = new(common.AsSpan());
        PlannedVariant[] items = [.. Enumerable.Range(0, 51).Select(i =>
            new PlannedVariant($"Set {i}", Path.Combine(folder, $"stress-{i}.wav"),
                i switch { 1 => unique, 2 => duplicate, _ => common }, profile,
                profile.Options.TotalMiB(state, ".wav"), 0, 0, false))];
        string[] order;
        using (var queue = new AudioExportQueue(stems, journal) { Available = Probe })
        {
            var jobs = queue.QueueVariants(new(items, [], [], false), paused: true);
            bool started = SpinWait.SpinUntil(() => !queue.CanMove(jobs[0], 1), TimeSpan.FromSeconds(5));
            int writes = queue.SnapshotWrites;
            var time = System.Diagnostics.Stopwatch.StartNew();
            bool moved = started;
            for (int i = 0; i < 20; i++) moved &= queue.MoveWaiting(queue.Jobs[^1], int.MinValue);
            time.Stop();
            order = [items[0].Path, .. items.Skip(31).Select(i => i.Path), .. items.Skip(1).Take(30).Select(i => i.Path)];
            long size = new FileInfo(journal).Length;
            Console.WriteLine($"Queue 1 + 50 x 1000 clips, 20 moves {time.Elapsed.TotalMilliseconds:F1} ms, index {size} bytes, {writes} snapshots");
            check("moving 50 large jobs rewrites only their compact index",
                moved && queue.Jobs.Select(j => j.Path).SequenceEqual(order) &&
                writes == 2 && queue.SnapshotWrites == writes && size < common.Length &&
                Directory.GetFiles(journal + ".mixes", "*.sidmix").Length == 2);
            CopyJournal(journal, journal + ".recovered");
        }
        var restart = System.Diagnostics.Stopwatch.StartNew();
        using (var recovered = new AudioExportQueue(stems, journal + ".recovered"))
        {
            restart.Stop();
            Console.WriteLine($"Queue restart {restart.Elapsed.TotalMilliseconds:F1} ms");
            check("the running job and 50 frozen mixes survive restart in their exact output order",
                recovered.Jobs.Select(j => j.Path).SequenceEqual(order) &&
                recovered.Jobs.All(j => j.Snapshot == (j.Path == items[1].Path ? unique : common)
                    && j.Status.State == ExportState.Interrupted && j.Options == profile.Options));
        }
        var index = JsonSerializer.Deserialize<SavedExport[]>(File.ReadAllText(journal), Mix.Json)!;
        string damaged = index.Single(e => e.Path == items[1].Path).SnapshotId!;
        string copied = journal + ".recovered";
        File.Delete(Path.Combine(copied + ".mixes", damaged + ".sidmix"));
        using (var missing = new AudioExportQueue(stems, copied))
            check("a missing snapshot leaves all other exports available",
                missing.CanRestore && missing.Jobs.Count(j => j.Status.State == ExportState.Interrupted) == 50 &&
                missing.Jobs.Single(j => j.Path == items[1].Path).Status.State == ExportState.Failed);
        File.WriteAllText(Path.Combine(journal + ".mixes", damaged + ".sidmix"), common);
        using var recovery = new AudioExportQueue(stems, journal) { Available = Probe };
        var broken = recovery.Jobs.Single(j => j.Path == items[1].Path);
        var ready = recovery.RestoreInterrupted(paused: true);
        check("one damaged snapshot is isolated, while 50 verified jobs can restart",
            recovery.CanRestore && broken.Status.State == ExportState.Failed &&
            broken.Status.Error?.Contains("checksum") == true && ready.Count == 50 &&
            ready.All(j => j.Snapshot == common) && recovery.SnapshotWrites == 0);
        recovery.CancelAll().GetAwaiter().GetResult();
        recovery.ClearFinished();
        check("only the last reference retires a snapshot", !Directory.Exists(journal + ".mixes"));
    }

    private static void ResumeSpace513(Action<string, bool> check, StemService stems, string folder, Mix mix)
    {
        string journal = Path.Combine(folder, "partial.json");
        string path = Path.Combine(folder, "partial.wav"), extra = Path.ChangeExtension(path, ".flac");
        string tracks = Directory.CreateDirectory(Path.Combine(folder, "partial tracks")).FullName;
        File.WriteAllBytes(extra, [1, 2]);
        File.WriteAllBytes(Path.Combine(tracks, "tune.wav"), [3, 4]);
        var options = new AudioExportOptions(Separate: true, Additional: AudioFormats.Flac);
        var saved = new SavedExport(path, mix.ToJson(), options, null, ExportState.Interrupted, DateTime.UtcNow,
            default, 0, null, new() { [extra] = ExportFiles.Stamp.OfOutput(extra)!.Value,
                [tracks] = ExportFiles.Stamp.OfOutput(tracks)!.Value });
        File.WriteAllText(journal, JsonSerializer.Serialize(new[] { saved }, Mix.Json));
        double main = AudioExportOptions.EstimatedMiB(mix, ".wav", false);
        double? Probe(string _, out string root) { root = "Test"; return 1 + main * 1.1; }
        using (var queue = new AudioExportQueue(stems, journal) { Available = Probe })
        {
            File.Move(extra, extra + ".pending");
            bool refused = false;
            try { queue.RestoreInterrupted(paused: true); }
            catch (IOException) { refused = true; }
            File.Move(extra + ".pending", extra);
            var job = queue.RestoreInterrupted(paused: true).Single();
            check("restore reserves missing formats but avoids charging published audio and tracks twice",
                refused && queue.JournalWrites == 1 && Math.Abs(job.Demand.Size - main) < 1e-8);
            var migrated = JsonSerializer.Deserialize<SavedExport[]>(File.ReadAllText(journal), Mix.Json)!.Single();
            check("the first successful write migrates an inline mix without changing its text",
                migrated.Snapshot == "" && migrated.SnapshotId?.Length == 64 &&
                File.ReadAllText(Path.Combine(journal + ".mixes", migrated.SnapshotId + ".sidmix")) == saved.Snapshot);
        }

        string broken = Path.Combine(folder, "bad-mix.json");
        File.WriteAllText(broken, JsonSerializer.Serialize(new[] { saved with { Snapshot = "{" },
            saved with { Path = Path.Combine(folder, "other.wav"), Snapshot = "null" } }, Mix.Json));
        using var recovery = new AudioExportQueue(stems, broken);
        int errors = 0;
        foreach (var job in recovery.Jobs.ToArray())
            try { recovery.Retry(job); }
            catch (IOException ex) when (ex.InnerException is JsonException or InvalidDataException) { errors++; }
        try { recovery.RestoreInterrupted(paused: true); }
        catch (IOException ex) when (ex.InnerException is JsonException) { errors++; }
        check("invalid embedded mixes produce recoverable errors without replacing interrupted jobs",
            errors == 3 && recovery.JournalWrites == 0 && recovery.Jobs.All(j => j.Status.State == ExportState.Interrupted));
    }

    private static void Document(Action<string, bool> check, string root)
    {
        // Use offline sources so background tempo analysis cannot change the edit history.
        using var document = new MixDocument(new Settings());
        var mix = Arrangement(Path.Combine(root, "offline.sid"), Path.Combine(root, "missing.sid"));
        string path = Path.Combine(root, "history.sidmix");
        document.OpenLoaded(mix, path);
        string original = document.Snapshot;
        document.Edit(() => document.Mix.StoreVariant("Intro"), "Save mix variant");
        document.Undo();
        check("saving a variant is a single undo step back to the clean project",
            document.Snapshot == original && !document.IsModified && !document.CanUndo);
        document.Redo();
        document.Edit(() =>
        {
            document.Mix.Clips[0].Tracks[0].Mute = true;
            document.Mix.Setlist.Clear();
            document.Mix.Range = null;
            document.Mix.Gain = 0.3;
        });
        document.Select(document.Mix.Clips[0]);
        string changed = document.Snapshot;
        var entry = document.Mix.Variants!.Single();
        int past = document.History.Past;
        document.UseVariant(entry);
        string opened = document.Snapshot;
        check("opening a variant restores its mix, clears selection and keeps the project path and variant list",
            document.History.Past == past + 1 && document.Mix.WorkingCopy().ToJson() == original &&
            document.SelectedId is null && document.Mix.Variants?.Count == 1 && document.FilePath == path);
        document.Undo();
        check("one undo returns to the exact previous working arrangement", document.Snapshot == changed && document.CanRedo);
        document.Redo();
        check("redo restores the variant as an independently editable copy", document.Snapshot == opened &&
            !ReferenceEquals(document.Mix.Clips[0], document.Mix.Variants!.Single().State.Clips[0]));
        document.Edit(() => document.Mix.Clips[0].Tracks[0].Volume.Points.Clear());
        check("editing a reopened variant does not change its saved state", document.Mix.Variants!.Single().State.ToJson() == original);
    }
}
