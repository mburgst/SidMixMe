using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Library;

internal static class LibraryScanChecks
{
    internal static async Task Run(Action<string, bool> check, string folder, StemService stems)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "library-scan")).FullName;
        string file = Path.Combine(root, "first.SID");
        byte[] source = MixChecks.Tune(true, 23);
        source[15] = 2;
        File.WriteAllBytes(file, source);
        File.WriteAllText(Path.Combine(root, "broken.sid"), "broken");
        var request = new ScanRequest(root, AllSongs: true, Duty: 100, Paused: true);
        using (var facts = new TuneFacts(stems, (_, _) => 5, default))
        {
            var scanner = facts.Scanner;
            scanner.Start(request);
            scanner.Busy = true;
            scanner.Pause(false);
            // An unscheduled worker also has Done == 0. Start the observation
            // only when the unpaused worker has actually yielded to Busy.
            bool yielded = SpinWait.SpinUntil(() => scanner.WaitingForForeground || scanner.Completion.IsCompleted,
                TimeSpan.FromSeconds(5));
            await Task.Delay(180);
            check("library scans yield to foreground work", yielded && scanner.WaitingForForeground
                && scanner.Status is { Total: 0, Done: 0 } && !scanner.Completion.IsCompleted);
            scanner.Busy = false;
            await scanner.Completion.WaitAsync(TimeSpan.FromSeconds(60));
            check("library scan finds both songs and skips one damaged file",
                scanner.Status is { Total: 2, Done: 2, Analysed: 2, Errors: 1 } && facts.Get(file, 2) is not null);
            facts.SavedBpm = (_, song) => song == 2 ? 110 : null;
            check("bridge coverage optionally includes all measured subtunes once, beginning with the chosen song",
                facts.BridgeSongs(file, 2, false).SequenceEqual([2]) && facts.BridgeSongs(file, 2, true).SequenceEqual([2, 1])
                && facts.BridgeSongs(file, 0, true).Order().SequenceEqual([1, 2]));
            check("browser overlay of manually saved tempos is song-specific", facts.Get(file, 2)?.Bpm == 110 && facts.Get(file, 1)?.Bpm != 110);
        }
        using var again = new TuneFacts(stems, (_, _) => 5, default);
        again.Scanner.Start(request with { Paused = false });
        await again.Scanner.Completion.WaitAsync(TimeSpan.FromSeconds(60));
        check("a resumed scan reuses both songs without rescanning", again.Scanner.Status is { Reused: 2, Analysed: 0 });
        string collection = Directory.CreateDirectory(Path.Combine(root, "collection")).FullName;
        string docs = Directory.CreateDirectory(Path.Combine(collection, "DOCUMENTS")).FullName;
        File.WriteAllLines(Path.Combine(docs, "Songlengths.md5"), Enumerable.Range(1, 807).Select(i => $"; /entry-{i}.sid"));
        var settings = new Settings { HvscFolder = collection };
        using var browser = new TuneBrowser(settings);
        browser.Load();
        if (!SpinWait.SpinUntil(() => !browser.IsBusy, TimeSpan.FromSeconds(30))) throw new TimeoutException("Browser index");
        var page = new LibrarySearch(settings, again, 2);
        var last = browser.Find("", page);
        check("a third results page shows the remaining tunes", page.Total == 807 && last.Items.Count == 7
            && last.Items[0].File.EndsWith("entry-801.sid"));
        settings.Library = new(Minimum: 80);
        var first = new LibrarySearch(settings, again);
        browser.Find("", first);
        var second = new LibrarySearch(settings, again, attempted: [.. first.Pending]);
        browser.Find("", second);
        check("Analyse more skips the previous 200 candidates", first.Pending.Count == 200
            && second.Pending.Count == 200 && !first.Pending.Intersect(second.Pending).Any());
        string unknown = Path.Combine(collection, "entry-1.sid");
        settings.UpdateCard(unknown, new(1, 1, 5));
        settings.UpdateCard(unknown, new(2, 1, 4));
        settings.Library = new(Minimum: 80, Rating: 4);
        var smart = new LibrarySearch(settings, again);
        smart.Includes(new(unknown, "Many songs", "", ""), null);
        check("smart playlists request each rated subtune of the same SID",
            smart.Pending.SequenceEqual([(unknown, 1), (unknown, 2)]));
        var more = new LibrarySearch(settings, again, attempted: [(unknown, 1)]);
        more.Includes(new(unknown, "Many songs", "", ""), null);
        check("a measured or attempted song does not mask a pending sibling",
            more.Pending.SequenceEqual([(unknown, 2)]));
        PersonalLibraryChecks.Run(check, root, file, again, browser);
    }
}
