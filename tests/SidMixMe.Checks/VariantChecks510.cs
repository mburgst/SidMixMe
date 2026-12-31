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
        Files(check, root);
        Transfers(check, root);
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
        Clip a = Tune("early.sid"), b = Tune("late.sid");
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
        var jobs = queue.QueueVariants(current.Variants, root, ".wav", paused: true);
        check("variant exports get two unique, non-replacing destinations without a working mix swap",
            jobs.Count == 2 && jobs[0].Path != jobs[1].Path && jobs.All(j => Path.GetDirectoryName(j.Path) == root &&
            j.Path != existing) && File.ReadAllText(existing) == "keep" && before == current.ToJson());
        queue.CancelAll().GetAwaiter().GetResult();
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
