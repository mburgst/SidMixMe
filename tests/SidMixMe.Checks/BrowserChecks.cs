using System.Text;
using SidMixMe;
using SidMixMe.Gui;
using SidMixMe.Library;

internal static class BrowserChecks
{
    public static void Run(Action<string, bool> check)
    {
        string? previous = Environment.GetEnvironmentVariable(AppFolders.OverrideVariable);
        string folder = Directory.CreateTempSubdirectory("sidmixme-browser-").FullName;
        try
        {
            Environment.SetEnvironmentVariable(AppFolders.OverrideVariable, folder);
            string own = Directory.CreateDirectory(Path.Combine(folder, "own")).FullName;
            string hvsc = Directory.CreateDirectory(Path.Combine(folder, "collection")).FullName;
            string documents = Directory.CreateDirectory(Path.Combine(hvsc, "DOCUMENTS")).FullName;
            string lengths = Path.Combine(documents, "Songlengths.md5");
            string stil = Path.Combine(documents, "STIL.txt");
            File.WriteAllText(lengths, "; /second.sid\n; /third.sid\n");
            File.WriteAllText(stil, "/second.sid\nCOMMENT: preview\n");
            Header(Path.Combine(own, "first.sid"), "Storm rider", "Darwin", "1987");
            Header(Path.Combine(hvsc, "second.sid"), "Storm", "Darvin", "1989");
            Header(Path.Combine(hvsc, "third.sid"), "Café II", "Storm", "1993");

            TuneIndex files = TuneIndex.FromFolder(own, default);
            TuneIndex collection = TuneIndex.Load(hvsc, lengths, stil, null, default);
            var matches = new TuneIndex.Matches("storm", 1);
            matches.Search(files);
            matches.Search(collection, hvsc);
            check("the best title across folders wins even when earlier hits fill the list",
                matches.Total == 3 && matches.Shown.Single().Tune.Title == "Storm");
            check("an empty query lists in order and counts hits beyond the limit",
                collection.Find("", 1) is ([{ Path: "/second.sid" }], 2));
            check("search combines year ranges, accents, numbers and field names",
                collection.Find("title:cafe 2 by:storm 1992-1993", 5) is ([{ Title: "Café II" }], 1)
                && collection.Find("stil:preview year:1989", 5) is ([{ Title: "Storm" }], 1));

            var settings = new Settings { Folders = [own, own], HvscFolder = hvsc };
            using var browser = new TuneBrowser(settings);
            browser.Load();
            check("the browser finishes indexing local folders and the collection",
                SpinWait.SpinUntil(() => !browser.IsBusy, TimeSpan.FromSeconds(15)));
            (List<TuneItem> items, _) = browser.Find("storm");
            check("one list in order of relevance, with the right file names",
                items is [{ Title: "Storm" }, { Title: "Storm rider" }, { Title: "Café II" }]
                && items[0].File == Path.Combine(hvsc, "second.sid")
                && Path.GetFullPath(items[1].File) == Path.Combine(own, "first.sid"));
            check("a real hit suppresses spelling guesses in other folders",
                browser.Find("author:darvin").Items is [{ Title: "Storm" }]);
            check("a typo with no literal hit suggests nearby names",
                browser.Find("author:darwn").Items is [{ Title: "Storm rider" }]);
            BrowserChecks512.Run(check, browser, items);
            settings.HvscFolder = Path.Combine(folder, "missing");
            browser.Load();
            check("a missing collection is reported and local matches are still shown",
                SpinWait.SpinUntil(() => !browser.IsBusy, TimeSpan.FromSeconds(15))
                && browser.Find("storm") is ([{ Title: "Storm rider" }], string status) && status.Contains("HVSC unavailable"));
            settings.HvscFolder = null;
            settings.Folders.Clear();
            browser.Load();
            check("removing all folders clears the results and explains where to add one",
                browser.Find("storm") is ([], string note) && note.Contains("Folders"));

            var row = new TuneItem("file.sid", "title", "");
            var fact = new TuneFact(120, "Am");
            row.Show(fact, 120, "Am");
            bool fit = row.Fits && row.Facts.Contains("120 BPM");
            row.Show(fact, 94, "Am");
            bool changed = !row.Fits && row.Facts.Contains("120 BPM");
            row.Show(null, 120, "Am");
            check("tempo and key hints respond to the mix and clear with their source",
                fit && changed && !row.Fits && row.Facts.Length == 0);

            // Exercise the parallel scan and bounded result list with just two files.
            File.WriteAllLines(lengths, Enumerable.Repeat("; /third.sid", 1024).Append("; /second.sid"));
            collection = TuneIndex.Load(hvsc, lengths, stil, null, default);
            (List<FoundTune> shown, int total) = collection.Find("storm", 400);
            check("a better hit at the very end beats 1,024 author matches",
                total == 1025 && shown.Count == 400 && shown[0].Title == "Storm"
                && shown.Skip(1).All(t => t.Author == "Storm"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppFolders.OverrideVariable, previous);
            Directory.Delete(folder, recursive: true);
        }
    }

    // Only the header fields read by the browser. No playable data needed.
    private static void Header(string path, string title, string author, string year)
    {
        var header = new byte[0x76];
        "PSID"u8.CopyTo(header);
        Encoding.Latin1.GetBytes(title, header.AsSpan(0x16));
        Encoding.Latin1.GetBytes(author, header.AsSpan(0x36));
        Encoding.Latin1.GetBytes(year, header.AsSpan(0x56));
        File.WriteAllBytes(path, header);
    }
}
