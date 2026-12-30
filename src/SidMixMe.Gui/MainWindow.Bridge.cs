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

    internal async void FindBridge(Clip next, bool replace = false, bool timeline = false)
    {
        var mix = _document.Mix;
        int index = mix.Setlist.IndexOf(next);
        if (replace && (!BridgeFinder.CanReplace(mix, index, timeline) || timeline && _links.NeedsUpdate))
        {
            Say(timeline ? "Replace requires a linked automatic tune. Update the mix first or replace in the setlist."
                : "Choose a tune with a neighbour outside a locked or custom transition.");
            return;
        }
        if (!replace && index <= 0) { Say("Choose the second tune of the pair to bridge."); return; }
        if (!replace && mix.Clips.Any(c => c.SourceId == next.Id && (c.LockTransition || c.Transition != null)))
        {
            Say("Keep the edited pair together. Unlock the transition and restore project defaults before adding a bridge.");
            return;
        }
        var project = _document.Revision;
        Clip[] setlist = [.. mix.Setlist.Select(c => c.Copy())];
        var options = _document.Options;
        double gain = mix.Gain;
        int colours = Colours.Tunes.Length;
        Mix? original = timeline ? new Mix
        {
            Clips = [.. mix.Clips.OrderBy(c => c.Start).Select(c => c.Copy())], Setlist = [.. setlist], Options = options, Gain = gain
        } : null;
        var a = setlist.ElementAtOrDefault(index - 1);
        var b = setlist.ElementAtOrDefault(index + (replace ? 1 : 0));
        BridgeTrial? baseline = null;
        var songs = new Dictionary<string, int>(_settings.Songs);
        var dialog = PanelWindow(replace ? "Replace tune" : "Find a bridge", 748);
        using var lifetime = new CancellationTokenSource();
        var cancel = lifetime.Token;
        using var session = new DraftLoop(_document);
        var list = new ListBox { Name = "BridgeList", Height = replace ? 88 : 112 };
        var allSongs = new CheckBox { Content = "Analysed subtunes", Name = "BridgeSubtunes", IsChecked = _settings.BridgeSubtunes };
        var favouritesFirst = new CheckBox { Content = "Prefer favourites", Name = "BridgeStars", IsChecked = _settings.PreferFavourites };
        var skipRepeats = new CheckBox { Content = "Skip repeats", Name = "BridgeSkip", IsChecked = _settings.ExcludeRepeats };
        ToolTip.SetTip(allSongs, "Include every measured song in each SID. Analyse library can index the others.");
        ToolTip.SetTip(favouritesFirst, "Use your stars to break ties between equally suitable songs.");
        ToolTip.SetTip(skipRepeats, "Ignore songs already in this setlist, even copies under different names.");
        bool updating = false, selected = false;
        var intro = new TextBlock { Name = "BridgeIn", TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        var exit = new TextBlock { Name = "BridgeOut", TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        var compare = new TextBlock { Name = "ReplacementFacts", IsVisible = replace, TextWrapping = TextWrapping.Wrap };
        var progress = new TextBlock { Name = "BridgeProgress", TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = text => status.Text = text;
        var left = new Button { Content = "Hear first" };
        var right = new Button { Content = "Hear second" };
        var oldLeft = new Button { Content = "Original in", IsVisible = replace && a != null };
        var oldRight = new Button { Content = "Original out", IsVisible = replace && b != null };
        if (replace)
        {
            left.Content = "New in";
            right.Content = "New out";
        }
        left.IsVisible = a != null;
        right.IsVisible = b != null;
        var stop = new Button { Content = "Stop" };
        var more = new Button { Content = "Find more" };
        var insert = new Button { Content = replace ? "Replace" : "Insert", Classes = { "accent" } };
        List<BridgeTrial> results = [];
        BridgeTrial? Choice() => results.ElementAtOrDefault(list.SelectedIndex);
        static string Facts(BridgeTrial trial)
        {
            var c = trial.Candidate;
            string bpm = c.Bpm is double tempo ? $"{tempo:0.#} BPM" : "No grid";
            string energy = trial.Energy is double value ? $"{value:P0}" : "unknown";
            return $"{bpm}  ·  {c.Key ?? "Key unknown"}  ·  Energy {energy}  ·  Plays {TimelineView.Clock(trial.PlayTime, true)}  ·  Mix {TimelineView.Clock(trial.Duration, true)}";
        }
        void Explain()
        {
            session.Stop();
            var pick = Choice();
            left.IsEnabled = right.IsEnabled = insert.IsEnabled = pick != null;
            oldLeft.IsEnabled = oldRight.IsEnabled = baseline != null;
            string Score(int? old, TransitionRating current) =>
                (old == null ? "" : $"{old} → ") + $"{current.Score}/100   ·   {current.Reason}";
            intro.Text = pick is not { HasInto: true } ? "" : $"In   {Score(baseline?.Into.Score, pick.Into)}";
            exit.Text = pick is not { HasOut: true } ? "" : $"Out   {Score(baseline?.Out.Score, pick.Out)}";
            compare.Text = baseline == null || pick == null ? "" :
                $"Original   {Facts(baseline)}\nNew         {Facts(pick)}   ({pick.Duration - baseline.Duration:+0.0;-0.0;0.0} s)";
            ToolTip.SetTip(intro, intro.Text);
            ToolTip.SetTip(exit, exit.Text);
            ToolTip.SetTip(list, pick?.Candidate.File);
        }
        void Hear(bool second, bool previous = false)
        {
            if ((previous ? baseline : Choice()) is not { } choice) return;
            var (from, to) = PreviewRange(choice.Plan.Clips[index + (second ? 1 : 0)]);
            session.Start(choice.Plan, from, to);
        }
        left.Click += (_, _) => Hear(false);
        right.Click += (_, _) => Hear(true);
        oldLeft.Click += (_, _) => Hear(false, true);
        oldRight.Click += (_, _) => Hear(true, true);
        stop.Click += (_, _) => session.Stop();
        list.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            selected = Choice() is not null;
            Explain();
        };
        insert.Click += (_, _) =>
        {
            if (Choice() is not { Candidate: var candidate } choice) return;
            if (project != _document.Revision || _document.IsEditing)
            {
                progress.Text = "The project changed. Reopen this search.";
                return;
            }
            if (MixFile.Md5Of(candidate.File) != candidate.Md5)
            {
                progress.Text = "The selected file changed. Reopen this search.";
                return;
            }
            if (replace)
            {
                if (!BridgeFinder.CanReplace(mix, index, timeline) || mix.Setlist[index] != next) return;
                session.Stop();
                _document.Edit(() =>
                {
                    mix.Setlist[index] = candidate;
                    if (!timeline) return;
                    mix.Clips = choice.Plan.Clips;
                    mix.AppliedSetlist = SetlistState.Capture(mix);
                }, $"Replace {next.Title} with {candidate.Title}");
                MarkListed(candidate.Id);
                if (timeline) { _document.Select(choice.Played); Timeline.Reveal(choice.Played); }
                dialog.Close();
                Say($"Replaced {next.Title} with {candidate.Title}. " + (timeline ? "Mix updated." : "The timeline is unchanged."));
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
                Margin = new Thickness(14), Spacing = 6, Children =
                {
                    new TextBlock { Text = $"{a?.Title ?? "Start"}   →   {(replace ? next.Title : "?")}   →   {b?.Title ?? "End"}", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = timeline ? "Replace updates the setlist and timeline together. One undo restores both."
                        : replace ? "Automatic preview. Replace changes only the setlist. To update both, start from the timeline."
                        : "Both transitions use an automatic setlist preview. Insert changes only the setlist.", TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { allSongs, favouritesFirst, skipRepeats } },
                    list, compare, intro, exit, progress,
                    new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { oldLeft, left, oldRight, right, stop, more } },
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
            results = [.. results.OrderByDescending(t => t.Fit(baseline))
                .ThenByDescending(t => _settings.PreferFavourites && favourites.Contains(t.Candidate.File))
                .ThenBy(t => t.Candidate.Title, StringComparer.Ordinal).ThenBy(t => t.Candidate.Song)];
            updating = true;
            list.ItemsSource = results.Select(t =>
                $"{(t.HasInto ? t.Into.Score.ToString() : "—"),3} → {(t.HasOut ? t.Out.Score.ToString() : "—"),3}   ·   {(t.Candidate.Bpm is double bpm ? $"{bpm:0.#} BPM" : "No grid")}  {t.Candidate.Key}   ·   {(favourites.Contains(t.Candidate.File) ? "★ " : "")}{t.Candidate.Title}   ·   Song {t.Candidate.Song}   {t.Candidate.Author}").ToArray();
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
                    if (a is { Analysis: null }) await Measure(a, false);
                    if (b is { Analysis: null }) await Measure(b, false);
                    BridgePlans? plans = null;
                    if (!replace) _bridgePlans = plans = BridgePlans.Prepare(_bridgePlans, setlist, index, options, gain);
                    else if (baseline == null)
                    {
                        if (setlist[index].Analysis == null) await Measure(setlist[index], false);
                        baseline = original == null ? BridgeFinder.Build(setlist, index, options, gain, cancel)
                            : BridgeFinder.Rate(setlist[index], index, original, options);
                    }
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
                        if (replace) considered.Add((next.Md5 ?? setlist[index].Analysis?.ContentId ?? MixFile.Md5Of(next.File), next.Song));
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
                            var trial = plans != null ? plans.Evaluate(candidate, cancel) :
                                BridgeFinder.Replace(setlist, index, candidate, options, gain, original, colours, cancel);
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
