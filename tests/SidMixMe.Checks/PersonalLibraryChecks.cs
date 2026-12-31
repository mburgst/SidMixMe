using System.Text;
using System.Text.Json;
using SidMixMe.Gui;
using SidMixMe.Library;
using SidMixMe.Mixing;

internal static class PersonalLibraryChecks
{
    internal static void Run(Action<string, bool> check, string root, string file, TuneFacts facts, TuneBrowser browser)
    {
        string db = Path.Combine(root, "profile");
        string copy = Path.Combine(root, "copy.sid");
        File.Copy(file, copy);
        string id = MixFile.Md5Of(file)!;
        var legacy = new
        {
            Cards = new Dictionary<string, SongCard[]>
            {
                [file] = [new(1, 1, 4, "demo", "Good", ["Night"]), new(2, 1, 5, "extra", Uses: 3)],
                [copy] = [new(1, 1, 3, "party", "Replay", ["Night"])]
            },
            Collections = new Crate[] { new("Night"), new("Party", new(Rating: 4, Tag: "party")) }
        };
        var settings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(legacy))!;
        settings.LoadLibrary(db);
        string path = Path.Combine(db, PersonalLibrary.FileName);
        check("legacy JSON becomes one SQLite record per content ID with separate songs and aliases",
            settings.LibraryMessage is null && settings.LegacyCards is null && settings.LegacyLists is null &&
            settings.Catalogue.Snapshot().Records.Count == 1 && settings.Card(file, 1) == settings.Card(copy, 1) &&
            settings.Card(copy, 2) is { Stars: 5, Uses: 3 } && File.Exists(path + ".bak") &&
            !JsonSerializer.Serialize(settings).Contains("copy.sid"));
        var reload = PersonalLibrary.Open(db, out var names, out bool recovered);
        check("the committed library retains ratings, joined notes and both kinds of playlist",
            !recovered && names.Count == 2 && reload.Snapshot().Card(file, 1) is { Stars: 4 } card &&
            card.Notes.Contains("Replay") && card.Notes.Contains("Good") && card.Matches(names[1].Rule!));
        settings.Library = new(3, Crate: "Night");
        var crate = browser.Find("", new LibrarySearch(settings, facts), true);
        check("a crate lists one available copy of a song even when it lives in multiple folders",
            crate.Items.Count == 1 && crate.Items[0].FixedSong == 1);
        foreach (string preferred in new[] { file, copy })
        {
            settings.CrateSource = preferred;
            var chosen = browser.Find("", new LibrarySearch(settings, facts), true);
            check("a manual crate keeps the selected alias even if another path sorts first",
                chosen.Items.Count == 1 && chosen.Items[0].File == preferred && chosen.Items[0].FixedSong == 1);
        }
        File.Move(copy, copy + ".offline");
        try
        {
            var fallback = browser.Find("", new LibrarySearch(settings, facts), true);
            check("a crate falls back to the available copy after a drive goes offline",
                fallback.Items.Count == 1 && fallback.Items[0].File == file);
        }
        finally { File.Move(copy + ".offline", copy); }
        settings.CrateSource = null;
        var order = new LibrarySearch(settings, facts) { Order = BrowserOrder.Rating, Descending = true };
        var both = order.Sorted([new(file, "first", "") { FixedSong = 1 }, new(file, "second", "") { FixedSong = 2 }]);
        check("global browser ordering uses individual song ratings and measured energy survives a scan restart",
            both[0].FixedSong == 2 && facts.Energy(file, 1) is >= 0);
        var all = browser.Find("", new LibrarySearch(new Settings(), facts) { Order = BrowserOrder.Title }, true);
        check("whole-playlist actions reach beyond the browser page", all.Items.Count == 807);
        var paging = new Settings { BrowserOrder = BrowserOrder.Title };
        var first = browser.Find("", new LibrarySearch(paging, facts));
        var last = new LibrarySearch(paging, facts, 2);
        var page = browser.Find("", last, paging: true);
        check("sorted pages reuse the stable result and materialise only the visible rows",
            first.Items.SequenceEqual(all.Items.Take(400)) && page.Items.SequenceEqual(all.Items.Skip(800)) && last.Reused);
        var reverse = new LibrarySearch(paging, facts, 1) { Descending = true };
        browser.Find("", reverse, paging: true);
        check("reversing the global order invalidates the page snapshot", !reverse.Reused);
        bool cancelled = false;
        try { browser.Find("", last, cancel: new(true), paging: true); }
        catch (OperationCanceledException) { cancelled = true; }
        check("a cancelled query cannot deliver a stale page", cancelled);

        using var encoded = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(reload.Export(names)));
        var portable = PersonalLibrary.ReadPortable(encoded);
        var restored = new PersonalLibrary();
        List<Crate> lists = [];
        restored.Merge(portable, lists);
        restored.Merge(portable, lists);
        var matches = MainWindow.FindPersonalFiles(restored.Snapshot(), [root], true, default);
        foreach (var (name, hash) in matches) restored.Observe(name, hash);
        check("portable JSON contains no paths and merges repeatedly without losing songs after a move",
            !Encoding.UTF8.GetString(encoded.ToArray()).Contains("copy.sid") && matches.Count == 2 && lists.Count == 2 &&
            restored.Snapshot().Card(copy, 2) is { Stars: 5, Uses: 3 } && restored.Snapshot().Songs(copy).Length == 2);
        var invalid = portable with { Records = new() { [file] = [new(1, 1, 99)] } };
        bool rejected = false;
        try { PersonalLibrary.ReadPortable(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(invalid))); }
        catch (InvalidDataException) { rejected = true; }
        check("portable libraries reject invalid content IDs and cards before merge", rejected);

        reload.Observe(copy, new string('0', 32));
        reload.Set(file, id, new(2, 1, 2));
        reload.Save(db, names);
        var updated = PersonalLibrary.Open(db, out _, out _).Snapshot();
        check("incremental writes change one rating and detach replacements without losing sibling ratings",
            updated.Card(copy, 1) == null && updated.Card(file, 2)?.Stars == 2 && updated.Card(file, 1)?.Stars == 4);
        File.WriteAllText(path, "damaged synthetic library");
        var backup = PersonalLibrary.Open(db, out names, out recovered);
        check("a damaged SQLite library is preserved and its verified daily backup restored",
            recovered && Directory.EnumerateFiles(db, "*.damaged").Any() && backup.Snapshot().Card(copy, 2)?.Stars == 5 &&
            names.Count == 2 && PersonalLibrary.Open(db, out _, out _).Snapshot().Card(file, 1)?.Stars == 4);

        Clip Read(string name, int song) => name == "missing" ? throw new FileNotFoundException() :
            new() { File = name, Md5 = id, Song = song == 3 ? 1 : song };
        var group = MainWindow.PrepareSongs([(file, 1), (copy, 1), ("missing", 1), (copy, 3), (copy, 2)],
            Read, [], 0, true, false, default);
        var random = MainWindow.PrepareSongs([(file, 1), (copy, 1), (copy, 2)], Read, [(id, 1)], 1, true, true, default);
        check("batch adds skip repeated content, changed and missing songs without dropping real subtunes",
            group.Repeats == 1 && group.Missing == 2 && group.Songs.Select(c => c.Song).SequenceEqual([1, 2]) &&
            random.Songs.Count == 1 && random.Songs[0].Song == 2);
    }
}
