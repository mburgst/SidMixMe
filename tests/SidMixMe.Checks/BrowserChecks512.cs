using System.Diagnostics;
using System.Text.Json;
using SidMixMe;
using SidMixMe.Audio;
using SidMixMe.Gui;
using SidMixMe.Library;
using SidMixMe.Sid;

internal static class BrowserChecks512
{
    // Attach at the same boundary as a verified cache restore. No filesystem
    // calls for the virtual rows, which can include a non-default subtune.
    private static void Attach(TuneFacts facts, string file, int song, double bpm)
    {
        var entry = new AnalysisCache.FileSongs(file, "0123456789abcdef0123456789abcdef");
        entry.Items.Add((song, 12, new TuneAnalysis(bpm, 0, "Am", 0) { GridEnergy = bpm / 200 }));
        facts.Attach(entry, 1, _ => 12);
    }

    internal static void Run(Action<string, bool> check, TuneBrowser browser, List<TuneItem> items)
    {
        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        using var facts = new TuneFacts(stems, (_, _) => 12, default);
        var settings = new Settings
        {
            BrowserOrder = BrowserOrder.BPM, BrowserDescending = true,
            Library = new(Minimum: 110, Maximum: 140), Songs = { [items[1].File] = 2 }
        };
        var first = new LibrarySearch(settings, facts, attempted: [(items[0].File, 0)]);
        var empty = browser.Find("storm", first);
        check("unknown music is counted, with attempted songs omitted from pending work",
            empty.Items.Count == 0 && first.Unknown == 3 && first.Pending.Count == 2 &&
            first.Pending.Contains((items[1].File, 2)) && !first.Pending.Contains((items[0].File, 0)));
        Attach(facts, items[0].File, 1, 115);
        Attach(facts, items[1].File, 1, 150);
        Attach(facts, items[2].File, 1, 98);
        var partial = new LibrarySearch(settings, facts);
        var one = browser.Find("storm", partial, refresh: true);
        check("a measured default song cannot replace a pending selected subtune",
            partial.Reused && partial.Updated == 3 && partial.Unknown == 1 &&
            partial.Pending.SequenceEqual([(items[1].File, 2)]) && one.Items.SequenceEqual([items[0]]));

        Attach(facts, items[1].File, 2, 128);
        bool stopped = false;
        try { browser.Find("storm", new LibrarySearch(settings, facts), cancel: new CancellationToken(true), refresh: true); }
        catch (OperationCanceledException) { stopped = true; }
        var update = new LibrarySearch(settings, facts);
        var live = browser.Find("storm", update, refresh: true);
        var full = browser.Find("storm", new LibrarySearch(settings, facts), allPages: true, allowLive: false);
        check("cancelled refresh replays just the changed file and matches a full search",
            stopped && update.Reused && update.Updated == 1 && update.Unknown == 0 && update.Pending.Count == 0 &&
            live.Items.SequenceEqual([items[1], items[0]]) && live.Items.SequenceEqual(full.Items));

        settings.Songs[items[1].File] = 1;
        var switched = new LibrarySearch(settings, facts);
        var changed = browser.Find("storm", switched, refresh: true);
        check("changing the selected song invalidates the previous filtered order",
            !switched.Reused && changed.Items.SequenceEqual([items[0]]));

        var result = Search(facts, 1200, 400);
        check("live refresh keeps the selected tune on its new page and every page matches a stable sort",
            result.Exact && result.AnchorPage > 0 && result.Updated == 1200);
    }

    private sealed record SearchResult(bool Exact, int Updated, int Hits, int AnchorPage,
        double IndexMs, double P95RefreshMs, double FullSortMs);

    private static SearchResult Search(TuneFacts facts, int count, int batch)
    {
        var settings = new Settings { BrowserOrder = BrowserOrder.BPM, BrowserDescending = true,
            Library = new(Minimum: 100, Maximum: 145) };
        var tunes = new FoundTune[count];
        for (int i = 0; i < count; i++)
        {
            string file = Path.Combine(AppFolders.Data, $"virtual-{i}.sid");
            tunes[i] = new FoundTune(file, $"Pulse {i}", "Generated", "1987");
            if (i % 100 == 0) settings.Songs[file] = 2;
        }
        var timer = Stopwatch.StartNew();
        var first = new LibrarySearch(settings, facts);
        var live = new TuneBrowser.LiveOrder("", first, []);
        foreach (var tune in tunes) live.Add(tune, tune.Path);
        var start = live.Page(first, default);
        double indexMs = timer.Elapsed.TotalMilliseconds;
        bool exact = start is { Count: 0 } && first.Unknown == count && first.Pending.Count == LibrarySearch.BatchSize;
        const int size = LibrarySearch.PageSize;
        var durations = new List<double>();
        int updated = 0, anchorPage = 0, hits = 0;
        double fullMs = 0;
        for (int i = 0; i < count; i += batch)
        {
            int from = i, end = Math.Min(i + batch, count);
            // Merge while other rows are still arriving. The bounded revision
            // log must deliver each row exactly once across these two reads.
            var restore = Task.Run(() =>
            {
                for (int n = from; n < end; n++)
                    Attach(facts, tunes[n].Path, n % 100 == 0 ? 2 : 1, n == 0 ? 105 : 80 + n % 80);
            });
            var reading = new LibrarySearch(settings, facts, i / batch);
            timer.Restart();
            var interim = live.Page(reading, default);
            double interimMs = timer.Elapsed.TotalMilliseconds;
            restore.GetAwaiter().GetResult();

            var filter = new LibrarySearch(settings, facts) { Anchor = (tunes[0].Path, null) };
            timer.Restart();
            var page = live.Page(filter, default);
            durations.Add(interimMs + timer.Elapsed.TotalMilliseconds);
            updated += reading.Updated + filter.Updated;
            anchorPage = filter.Page;
            hits = filter.Total;
            exact &= interim != null && page != null && updated == end && filter.Unknown == count - end &&
                filter.Pending.Count == Math.Min(LibrarySearch.BatchSize, count - end) &&
                page.Any(row => row.File == tunes[0].Path);
            if (end != count && end != count / 2) continue;

            // Independent, non-incremental filter and stable sort. Check the
            // anchor rank, pending order and every returned row including ties.
            timer.Restart();
            var reference = new LibrarySearch(settings, facts);
            var expected = reference.Sorted(tunes.Where(t => reference.Includes(t, null)),
                t => (t.Path, null, t.Title), default);
            fullMs = timer.Elapsed.TotalMilliseconds;
            exact &= hits == expected.Count && anchorPage == expected.FindIndex(t => t.Path == tunes[0].Path) / size &&
                filter.Pending.SequenceEqual(reference.Pending) && filter.Unknown == reference.Unknown;
            for (int offset = 0; offset < expected.Count; offset += size)
            {
                var next = new LibrarySearch(settings, facts, offset / size);
                var rows = live.Page(next, default);
                exact &= rows != null && next.Updated == 0 && next.Page == offset / size &&
                    rows.Select(row => row.Tune).SequenceEqual(expected.Skip(offset).Take(size));
            }
        }
        durations.Sort();
        return new(exact, updated, hits, anchorPage, indexMs, durations[(int)Math.Ceiling(0.95 * durations.Count) - 1], fullMs);
    }

    internal static int Benchmark()
    {
        const int count = 100000, batch = 2000, files = 24;
        string folder = Directory.CreateDirectory(Path.Combine(AppFolders.Data, "scan")).FullName;
        for (int i = 0; i < files; i++)
            File.WriteAllBytes(Path.Combine(folder, $"scan-{i}.sid"), MixChecks.Tune(true, (byte)(18 + i)));

        using var stems = new StemService(C64Roms.None, Player.SampleRate);
        using var facts = new TuneFacts(stems, (_, _) => 12, default);
        using var stop = new CancellationTokenSource();
        var audio = Task.Factory.StartNew(() => Playback(stop.Token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        SearchResult result;
        int blocks;
        try
        {
            facts.Scanner.Start(new ScanRequest(folder, Duty: 100));
            result = Search(facts, count, batch);
            facts.Scanner.Completion.GetAwaiter().GetResult();
        }
        finally
        {
            stop.Cancel();
            blocks = audio.GetAwaiter().GetResult();
        }
        var scan = facts.Scanner.Status;
        Console.WriteLine(JsonSerializer.Serialize(new { count, batch, result, scan.Done, scan.Analysed, scan.Errors, blocks }));
        return result.Exact && result.Updated == count && result.AnchorPage > 0 && scan.Done == files &&
            scan.Analysed == files && scan.Errors == 0 && blocks > 0 ? 0 : 1;
    }

    // Render synthetic stereo buffers concurrently with the catalogue work.
    // Compare every frame against a complete loop, without a sound device.
    private static int Playback(CancellationToken stop)
    {
        const int frames = 512, length = 2357, start = 4333;
        var plan = PlaybackLoopChecks.Ramp();
        var loop = new PlaybackLoop(start, start + length);
        var expected = new float[length * 2];
        loop.Render(new MixRenderer(Player.SampleRate), plan, start, expected);
        var renderer = new MixRenderer(Player.SampleRate);
        var samples = new float[frames * 2];
        int blocks = 0;
        do
        {
            long at = (long)blocks++ * frames;
            loop.Render(renderer, plan, start + at, samples);
            for (int i = 0; i < samples.Length; i++)
                if (!(Math.Abs(samples[i] - expected[(2 * at + i) % expected.Length]) < 1e-6f))
                    throw new InvalidDataException("Playback changed during library refresh.");
        }
        while (!stop.WaitHandle.WaitOne(10));
        return blocks;
    }
}
