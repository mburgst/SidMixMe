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
    }
}
