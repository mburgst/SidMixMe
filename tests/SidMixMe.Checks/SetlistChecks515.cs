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
