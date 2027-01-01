using SidMixMe.Files;
using SidMixMe.Mixing;

internal static class SetlistChecks515
{
    internal static void Run(Action<string, bool> check, string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "lists")).FullName;
        var hvsc = Path.Combine(folder, "C64Music");
        const string relative = "MUSICIANS/A/Artist/Beat.sid";
        string sid = Path.GetFullPath(Path.Combine(hvsc, relative));
        string own = Path.Combine(folder, "My, files ä.sid");
        Directory.CreateDirectory(Path.GetDirectoryName(sid)!);
        var data = MixChecks.Tune(true);
        data[15] = 2; // The generated player ignores the initial song number.
        File.WriteAllBytes(sid, data);
        File.WriteAllBytes(own, MixChecks.Tune(false));
        Clip Read(string file, int song) => new()
        {
            File = file, Song = Math.Clamp(song, 1, file == sid ? 2 : 1), Length = 90, Out = 90, Md5 = MixFile.Md5Of(file)
        };
        var first = Read(sid, 2);
        first.GridByHand = true;
        first.FirstBeat = 0.25;
        first.Bpm = 117;
        first.Pinned = first.SkipLeveling = true;
        first.MaxSeconds = 32;
        var second = Read(own, 1);
        second.Title = "A quote \" and comma,\nnext line";
        var playlist = new NamedSetlist("Warm-up", [first, second]);
        foreach (var ext in new[] { "json", "csv", "m3u8" })
        {
            string path = Path.Combine(folder, "set." + ext);
            SetlistFile.Save(path, playlist, hvsc);
            var contents = File.ReadAllText(path);
            var restored = SetlistFile.Load(path, hvsc, Read).Tunes;
            check($"{ext} setlist preserves the HVSC reference, occurrences, subtune and play settings",
                contents.Contains(MixFile.Prefix + "/" + relative) &&
                restored is [{ Song: 2, MaxSeconds: 32, Pinned: true, SkipLeveling: true }, { Song: 1 }] &&
                restored[0].File == sid && restored[1].File == own && restored[0].Id != first.Id &&
                (ext != "json" || restored[0] is { GridByHand: true, Bpm: 117, FirstBeat: 0.25 }));
        }

        var copyPath = Path.Combine(folder, "Renamed.sid");
        File.Copy(sid, copyPath);
        var renamed = Mix.NewEntry(first);
        renamed.File = copyPath;
        renamed.Directional = new TempoBounds(0, 7);
        var incoming = new NamedSetlist("More", [renamed, Read(sid, 1), Mix.NewEntry(renamed)]);
        var diff = SetlistComparison.Between(playlist, incoming, default);
        check("comparison pairs renamed SIDs by content, keeps subtunes and counts reprises by occurrence",
            diff.Rows.Length == 4 && diff.Rows[0] is { InA: 0, InB: 0, Difference: "tempo" } &&
            diff.Rows.Count(row => row.Status == "Only B") == 2 && diff.Rows[^1].Status == "Only A");
        var union = diff.Merge("Full", playlist, incoming);
        var all = playlist.Tunes.Concat(incoming.Tunes).Concat(union.Tunes).ToArray();
        check("merge preserves the first list, appends the extras in order and never shares an entry ID",
            union.Tunes.Select(c => c.Song).SequenceEqual([2, 1, 1, 2]) && union.Tunes[0].Directional == null &&
            union.Tunes[3].Directional == renamed.Directional && all.Select(c => c.Id).Distinct().Count() == all.Length);
        check("copying only a missing reprise keeps its settings",
            diff.MissingFromA(incoming, new HashSet<int> { 0, 2 }).Single().Directional == new TempoBounds(0, 7));
        var changed = Mix.NewEntry(renamed);
        changed.Gain = 0.6;
        changed.Cues.Add(12.5);
        var reordered = new NamedSetlist("Reordered", [Read(sid, 1), Mix.NewEntry(second), changed, Mix.NewEntry(renamed)]);
        var plan = SetlistComparison.Between(playlist, reordered, default);
        var fields = new Dictionary<int, SetlistFields> { [2] = SetlistFields.TempoLimits | SetlistFields.Cues };
        var combined = plan.Merge("Both", playlist, reordered, fields, orderByB: true);
        check("rank changes exclude unpaired additions and preserve an intentional reprise",
            plan.Rows.Count(m => m.Moved) == 2 && !diff.Rows.Any(m => m.Moved) &&
            combined.Tunes.Select(c => c.Song).SequenceEqual([1, 1, 2, 2]) && combined.Tunes[1].Title == second.Title);
        check("copying limits and cues keeps the original source path and volume",
            combined.Tunes[2].File == sid && combined.Tunes[2].Cues.SequenceEqual([12.5]) &&
            combined.Tunes[2].Gain == first.Gain && combined.Tunes[2].Directional == changed.Directional);
        fields[2] = SetlistFields.Level;
        var level = plan.Merge("Level", playlist, reordered, fields).Tunes[0];
        combined.Tunes[2].Cues.Clear();
        check("copying volume is independent of cues and tempo and preserves both lists",
            level.Gain == changed.Gain && level.Cues.Count == 0 && level.Directional == null &&
            first.Gain == 1 && first.Cues.Count == 0 && changed.Cues.Count == 1);
        File.WriteAllBytes(copyPath, MixChecks.Tune(false));
        check("a replaced file cannot silently collapse into another occurrence",
            SetlistComparison.Between(playlist, incoming, default).Rows[0] is { InA: null, Verified: false });
        var manual = Mix.NewEntry(first);
        manual.Speed = 1.1;
        manual.Tempo.Add(20, 1.12);
        Blend.SetListTempoPolicy(manual, true, 6, new(0, 99));
        check("protecting a setlist entry removes speed edits and preserves its dormant limits",
            manual.ProtectTempo && manual.Speed == 1 && manual.Tempo.IsEmpty && manual.TempoLimits(6) == (0, 0));
        Blend.SetListTempoPolicy(manual, false, 6, new(null, 99));
        check("one side can inherit while the opposite side has an explicit limit",
            manual.TempoLimits(12) == (0.06, 0.99));

        string plain = Path.Combine(folder, "plain.m3u8");
        File.WriteAllText(plain, "#EXTM3U\n#EXTINF:90,My file\nMy, files ä.sid\n");
        check("a relative path in a plain UTF-8 playlist resolves beside the playlist",
            SetlistFile.Load(plain, hvsc, Read).Tunes.Single().File == own);
        string csv = Path.Combine(folder, "bad.csv");
        File.WriteAllText(csv, "File,Song\n\"My, files ä.sid\",1\n\"My, files ä.sid\",2\n");
        bool refused = false;
        try { SetlistFile.Load(csv, hvsc, Read); }
        catch (InvalidDataException) { refused = true; }
        check("a missing subtune rejects the entire import", refused);

        var clip = first.Copy();
        clip.Id = Guid.NewGuid().ToString("N");
        clip.SourceId = first.Id;
        var mix = new Mix { Setlist = [first, second], Clips = [clip] };
        string timeline = new Mix { Clips = mix.Clips }.ToJson();
        mix.StoreVariant("Initial");
        mix.AddList(new("Late", []));
        mix.SwitchList(0);
        mix.SendEntries(0, new HashSet<string> { second.Id }, false);
        mix.SendEntries(0, new HashSet<string> { first.Id }, true);
        check("copies get fresh identities, moves retain theirs and switching leaves the timeline intact",
            mix.Setlist.Single().Id == second.Id && mix.ParkedTunes.First().Id != second.Id &&
            mix.ParkedTunes.Last().Id == first.Id && timeline == new Mix { Clips = mix.Clips }.ToJson());
        var variant = mix.Variants![0].State.WorkingCopy();
        variant.RestoreSetlists(mix);
        check("opening an older variant keeps new lists and resolves identities moved in the meantime",
            Mix.FromJson(variant.ToJson()).ParkedTunes.Count() == 2 && variant.Setlist[0].Id == first.Id);
        mix.Clips.Clear();
        mix.Variants = null;
        string archive = Path.Combine(folder, "lists.7z");
        ProjectPackage.Export(archive, mix, hvsc);
        var imported = MixFile.Load(ProjectPackage.Import(archive), null);
        check("a project package keeps audio referenced only by another setlist",
            imported.Lists().Count() == 2 && imported.ParkedTunes.Last().Song == 2 &&
            imported.ParkedTunes.Last().File != sid && File.ReadAllBytes(imported.ParkedTunes.Last().File).SequenceEqual(data));
        bool duplicate = false;
        mix.OtherSetlists![0] = new("main", []);
        try { Mix.FromJson(mix.ToJson()); }
        catch (InvalidDataException) { duplicate = true; }
        check("ambiguous project list names are rejected case-insensitively", duplicate);
        Placement(check);
    }

    private static void Placement(Action<string, bool> check)
    {
        static Clip Deck(string name, double start) => new()
        {
            File = name + ".sid", Title = name, Start = start, Bpm = 120, Length = 90, Out = 90
        };
        var first = Deck("First", 0);
        first.Pinned = true;
        var centre = Deck("Centre", 80);
        var next = Deck("Next", 160);
        var last = Deck("Last", 240);
        var move = new SetlistPlacement([first, centre, next, last], new HashSet<string> { centre.Id, last.Id }, new());
        check("insertion positions preserve the lifted order and avoid disturbing pins in the suggestion",
            move.Slots.Length == 3 && move.Best > 0 && !move.Slots[0].Eligible && move.AtBoundary(3) == 2 &&
            move.Order(2).Select(c => c.Id).SequenceEqual([first.Id, next.Id, centre.Id, last.Id]));
        var between = move.Preview(1, default);
        check("both outside handovers of the preview refer to the correct occurrences",
            between.Entry?.SourceId == centre.Id && between.Exit?.SourceId == next.Id && between.Seconds > 0 &&
            Math.Abs(between.Seconds - AutoMix.Estimate(move.Order(1), new()).Seconds) < 1e-6);
        var other = move.Preview(0, default);
        check("comparison preserves independent planned decks, keys, rates and both join ratings",
            between.Edge(false).Left?.SourceId == first.Id && between.Edge(true).Left?.SourceId == last.Id &&
            other.Entry == null && other.Exit?.SourceId == first.Id &&
            other.Summary(false).Contains("No neighbour") && between.Summary(false).Contains("120 → 120 BPM") &&
            between.Summary(true).Contains("/100") && !ReferenceEquals(other.Exit, between.Exit));
        var many = Enumerable.Range(0, 1000).Select(i => Deck($"Row {i}", 0)).ToArray();
        var positions = new SetlistPlacement(many, new HashSet<string> { many[800].Id }, new());
        check("all 1000 insertion slots map to stable drop boundaries",
            positions.Slots.Length == 1000 && positions.Slots.All(s => positions.AtBoundary(positions.Boundary(s.Index)) == s.Index));
        centre.FadeOut = new(80, 90);
        var snare = Deck("Sample", 100);
        snare.Sample = new(centre.Id, 0, 20, 24) { Layer = true };
        var kick = Deck("Insert", 180);
        kick.Sample = new(next.Id, 0, 20, 24) { Layer = true };
        var mix = new Mix { Clips = [first, centre, snare, next, kick, last] };
        var draft = centre.Copy();
        draft.Tempo.Add(0, 1.25);
        var placement = new TempoPlacement(mix, centre);
        var held = placement.Prepare(draft, TempoAnchor.Handover, true);
        check("hold the outgoing fade start at the same project time",
            held.Error == null && held.Shift == 0 && Math.Abs(held.Start + 80 / 1.25 - 160) < 1e-6);
        var end = placement.Prepare(draft, TempoAnchor.End, false);
        check("hold the end and expose a new gap before the edited tune",
            end.Error == null && end.End == 170 && end.LeftGap == 8 && end.RightGap == -10);
        var fixedStart = placement.Prepare(draft, TempoAnchor.Start, false);
        check("keep other decks fixed by default and identify the gap",
            fixedStart.Start == centre.Start && fixedStart.RightGap == 8);
        var ripple = placement.Prepare(draft, TempoAnchor.Start, true);
        var preview = placement.Preview(draft, ripple);
        check("ripple is private, preserves overlap and carries both hosts' samples",
            ripple.Error == null && ripple.RightGap == -10 && next.Start == 160 && snare.Start == 100 &&
            preview.Clips.Select(c => c.Start).SequenceEqual([0d, 80, 96, 142, 162, 222]));
        last.Locked = true;
        check("a protected tail blocks ripple instead of compressing an overlap",
            new TempoPlacement(mix, centre).Prepare(draft, TempoAnchor.Start, true).Error != null);
        last.Locked = false;
        snare.Locked = true;
        check("a locked sample cannot move under an edited host",
            new TempoPlacement(mix, centre).Prepare(draft, TempoAnchor.Start, false).Error != null);
        snare.Locked = false;
        placement.Apply(draft, ripple);
        check("applying a ripple uses the private preview times and curves",
            mix.ToJson() == preview.ToJson());
    }
}
