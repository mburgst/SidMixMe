using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private volatile BridgePlans? _bridgePlans;

    internal async void FindBridge(Clip next)
    {
        var mix = _document.Mix;
        int index = mix.Setlist.IndexOf(next);
        if (index <= 0) { Say("Choose the second tune of the pair to bridge."); return; }
        var previous = mix.Setlist[index - 1];
        if (mix.Clips.Any(c => c.SourceId == next.Id && (c.LockTransition || c.Transition != null)))
        {
            Say("Keep the edited pair together. Unlock the transition and restore project defaults before adding a bridge.");
            return;
        }
        var project = _document.Revision;
        Clip[] setlist = [.. mix.Setlist.Select(c => c.Copy())];
        var options = _document.Options;
        double gain = mix.Gain;
        var songs = new Dictionary<string, int>(_settings.Songs);
        var dialog = PanelWindow("Find a bridge", 680);
        using var lifetime = new CancellationTokenSource();
        var cancel = lifetime.Token;
        using var session = new DraftLoop(_document);
        var list = new ListBox { Name = "BridgeList", Height = 122 };
        var allSongs = new CheckBox { Content = "Analysed subtunes", Name = "BridgeSubtunes", IsChecked = _settings.BridgeSubtunes };
        var favouritesFirst = new CheckBox { Content = "Prefer favourites", Name = "BridgeStars", IsChecked = _settings.PreferFavourites };
        var skipRepeats = new CheckBox { Content = "Skip repeats", Name = "BridgeSkip", IsChecked = _settings.ExcludeRepeats };
        ToolTip.SetTip(allSongs, "Include every measured song in each SID. Analyse library can index the others.");
        ToolTip.SetTip(favouritesFirst, "Use your stars to break ties between equally suitable songs.");
        ToolTip.SetTip(skipRepeats, "Ignore songs already in this setlist, even copies under different names.");
        bool updating = false, selected = false;
        var intro = new TextBlock { Name = "BridgeIn", TextWrapping = TextWrapping.Wrap };
        var exit = new TextBlock { Name = "BridgeOut", TextWrapping = TextWrapping.Wrap };
        var progress = new TextBlock { Name = "BridgeProgress", TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = text => status.Text = text;
        var left = new Button { Content = "Hear first" };
        var right = new Button { Content = "Hear second" };
        var stop = new Button { Content = "Stop" };
        var more = new Button { Content = "Find more" };
        var insert = new Button { Content = "Insert", Classes = { "accent" } };
        List<BridgeTrial> results = [];
        BridgeTrial? Choice() => results.ElementAtOrDefault(list.SelectedIndex);
        void Explain()
        {
            session.Stop();
            var pick = Choice();
            left.IsEnabled = right.IsEnabled = insert.IsEnabled = pick != null;
            intro.Text = pick == null ? "" : $"First   {pick.Into.Score}/100   ·   {pick.Into.Reason}";
            exit.Text = pick == null ? "" : $"Second   {pick.Out.Score}/100   ·   {pick.Out.Reason}";
            ToolTip.SetTip(intro, intro.Text);
            ToolTip.SetTip(exit, exit.Text);
            ToolTip.SetTip(list, pick?.Candidate.File);
        }
        void Hear(bool second)
        {
            if (Choice() is not { } choice) return;
            var (from, to) = PreviewRange(choice.Plan.Clips[index + (second ? 1 : 0)]);
            session.Start(choice.Plan, from, to);
        }
        left.Click += (_, _) => Hear(false);
        right.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => session.Stop();
        list.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            selected = Choice() is not null;
            Explain();
        };
        insert.Click += (_, _) =>
        {
            if (Choice() is not { Candidate: var candidate }) return;
            if (project != _document.Revision || _document.IsEditing)
            {
                progress.Text = "The setlist changed. Find a bridge again.";
                return;
            }
            if (MixFile.Md5Of(candidate.File) != candidate.Md5)
            {
                progress.Text = "The selected file changed. Find a bridge again.";
                return;
            }
            if (_document.AddToSetlist(candidate.File, index, candidate.Song) is not { } added) return;
            MarkListed(added.Id);
            dialog.Close();
            Say($"Inserted {added.Title} before {next.Title} in the setlist. The timeline is unchanged.");
        };
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 8, Children =
                {
                    new TextBlock { Text = $"{previous.Title}   →   ?   →   {next.Title}", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = "Both transitions use an automatic setlist preview. Insert changes only the setlist.", TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { allSongs, favouritesFirst, skipRepeats } },
                    list, intro, exit, progress,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { left, right, stop, more } },
                    status, DialogButtons(dialog, "Cancel", insert)
                }
            }
        };
        var favourites = _settings.Favourites.ToHashSet(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var considered = new HashSet<(string?, int)>();
        var unknown = new Queue<(string File, int Song)>();
        var ranked = new Queue<(string File, int Song)>();
        string[]? files = null;
        bool indexed = false;

        async Task Measure(Clip clip, bool incoming)
        {
            var analysis = await _document.Facts.Analyse(clip.File, clip.Song, clip.Length, clip.Sound).WaitAsync(cancel).ConfigureAwait(false);
            clip.Analysis = analysis;
            if (incoming && analysis.ContentId is { } hash && _settings.Grids.TryGetValue(SavedGrid.Key(hash, clip.Song), out var saved))
                (clip.Bpm, clip.FirstBeat, clip.GridByHand, clip.GridAnchors) = (saved.Bpm, saved.FirstBeat, true, saved.Anchors);
            else if (!clip.Bpm.HasValue)
                (clip.Bpm, clip.FirstBeat) = (analysis.Bpm, analysis.FirstBeat);
            if (clip.Key == null) (clip.Key, clip.Tuning) = (analysis.Key, analysis.Tuning);
        }
        void ShowResult(BridgeTrial trial)
        {
            if (cancel.IsCancellationRequested) return;
            var old = Choice();
            results.Add(trial);
            results = [.. results.OrderByDescending(t => t.Score)
                .ThenByDescending(t => _settings.PreferFavourites && favourites.Contains(t.Candidate.File))
                .ThenBy(t => t.Candidate.Title, StringComparer.Ordinal).ThenBy(t => t.Candidate.Song)];
            updating = true;
            list.ItemsSource = results.Select(t =>
                $"{t.Into.Score,3} → {t.Out.Score,3}   ·   {(t.Candidate.Bpm is double bpm ? $"{bpm:0.#} BPM" : "No grid")}  {t.Candidate.Key}   ·   {(favourites.Contains(t.Candidate.File) ? "★ " : "")}{t.Candidate.Title}   ·   Song {t.Candidate.Song}   {t.Candidate.Author}").ToArray();
            list.SelectedIndex = old is not null && (session.Active || selected) ? results.IndexOf(old) : 0;
            updating = false;
            if (!ReferenceEquals(old, Choice())) Explain();
        }
        async Task SearchBatch()
        {
            more.IsEnabled = allSongs.IsEnabled = favouritesFirst.IsEnabled = skipRepeats.IsEnabled = false;
            progress.Text = "Looking for a match on both sides…";
            IProgress<string> report = new Progress<string>(text =>
            {
                if (!more.IsEnabled && !cancel.IsCancellationRequested) progress.Text = text;
            });
            bool prefer = _settings.PreferFavourites, all = _settings.BridgeSubtunes;
            int found = 0;
            try
            {
                await Task.Run(async () =>
                {
                    var a = setlist[index - 1];
                    var b = setlist[index];
                    if (a.Analysis is null) await Measure(a, false);
                    if (b.Analysis is null) await Measure(b, false);
                    var plans = BridgePlans.Prepare(_bridgePlans, setlist, index, options, gain);
                    _bridgePlans = plans;
                    IEnumerable<(string File, int Song)> Sort(List<(string File, int Song, double Cost)> entries) =>
                        entries.OrderBy(t => t.Cost).ThenByDescending(t => prefer && favourites.Contains(t.File))
                            .ThenBy(t => t.File, StringComparer.Ordinal).ThenBy(t => t.Song).Select(t => (t.File, t.Song));
                    if (!indexed)
                    {
                        // Only the first batch traverses the library. Later batches
                        // consume the ranked queue without repeating that work.
                        files ??= [.. _browser.BridgeFiles(cancel).Distinct()];
                        var measured = new List<(string File, int Song, double Cost)>();
                        unknown.Clear();
                        if (_settings.ExcludeRepeats)
                            foreach (var existing in setlist)
                                considered.Add((existing.Md5 ?? existing.Analysis?.ContentId ?? MixFile.Md5Of(existing.File), existing.Song));
                        foreach (string file in files)
                        {
                            cancel.ThrowIfCancellationRequested();
                            foreach (int song in _document.Facts.BridgeSongs(file, songs.GetValueOrDefault(file), all))
                                if (_document.Facts.Get(file, song) is { } known)
                                    measured.Add((file, song, BridgeFinder.Cost(a, known, b, options)));
                                else unknown.Enqueue((file, song));
                        }
                        ranked = new Queue<(string File, int Song)>(Sort(measured));
                        indexed = true;
                    }
                    // Measure at most twelve unknowns per request. Never hide
                    // already analysed subtunes behind an unmeasured default.
                    if (ranked.Count < 6 && unknown.Count > 0)
                    {
                        var pool = new List<(string File, int Song, double Cost)>();
                        int count = Math.Min(12, unknown.Count);
                        for (int i = 1; i <= count; i++)
                        {
                            cancel.ThrowIfCancellationRequested();
                            var (file, song) = unknown.Dequeue();
                            report.Report($"Measuring tempo and key…   {i} of {count}");
                            try { await _document.Facts.GridFor(file, song).WaitAsync(cancel).ConfigureAwait(false); }
                            catch (Exception ex) when (BridgeError(ex)) { continue; }
                            Rank(file, song);
                        }
                        while (ranked.TryDequeue(out var row)) Rank(row.File, row.Song);
                        foreach (var row in Sort(pool)) ranked.Enqueue(row);
                        void Rank(string file, int song)
                        {
                            if (_document.Facts.Get(file, song) is { } fact)
                                pool.Add((file, song, BridgeFinder.Cost(a, fact, b, options)));
                        }
                    }
                    while (found < 6 && ranked.TryDequeue(out var row))
                    {
                        cancel.ThrowIfCancellationRequested();
                        try
                        {
                            var candidate = _document.NewClip(row.File, row.Song);
                            if (row.Song != 0 && row.Song != candidate.Song || !considered.Add((candidate.Md5, candidate.Song))) continue;
                            report.Report($"Checking both transitions…   {found + 1}   ·   {candidate.Title}");
                            await Measure(candidate, true);
                            var trial = plans.Evaluate(candidate, cancel);
                            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ShowResult(trial));
                            found++;
                        }
                        catch (Exception ex) when (BridgeError(ex)) { }
                    }
                }, cancel);
                cancel.ThrowIfCancellationRequested();
                progress.Text = found == 0 ? "No new matches. Try Find more or analyse more tunes under Folders…"
                    : $"{results.Count} {(results.Count == 1 ? "suggestion" : "suggestions")}   ·   Scores for both transitions, out of 100.";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception e) when (BridgeError(e)) { progress.Text = e.Message; }
            finally
            {
                allSongs.IsEnabled = favouritesFirst.IsEnabled = skipRepeats.IsEnabled = true;
                more.IsEnabled = ranked.Count > 0 || unknown.Count > 0;
            }
        }
        async void OptionsChanged(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            _settings.BridgeSubtunes = allSongs.IsChecked == true;
            _settings.PreferFavourites = favouritesFirst.IsChecked == true;
            _settings.ExcludeRepeats = skipRepeats.IsChecked == true;
            selected = indexed = false;
            considered.Clear();
            results.Clear();
            list.ItemsSource = null;
            Explain();
            await SearchBatch();
        }
        allSongs.IsCheckedChanged += OptionsChanged;
        favouritesFirst.IsCheckedChanged += OptionsChanged;
        skipRepeats.IsCheckedChanged += OptionsChanged;
        static bool BridgeError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or ArgumentException or NotSupportedException;
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Opened += async (_, _) => await SearchBatch();
        more.Click += async (_, _) => await SearchBatch();
        Explain();
        await dialog.ShowDialog(this);
    }
}
