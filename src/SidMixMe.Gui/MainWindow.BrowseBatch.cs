using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _observed = new();

    private TuneItem[] MarkedSongs() => [.. TuneList.Selection.SelectedIndexes.Order()
        .Select(index => TuneList.Items[index]).OfType<TuneItem>()];

    // Freeze the selected subtune before leaving the UI thread. A replacement
    // file with fewer songs must not silently fall back to its default song.
    private (string File, int Song)[] SongRequests(IEnumerable<TuneItem> items) => [.. items.Select(row =>
        (row.File, row.FixedSong ?? _settings.Songs.GetValueOrDefault(row.File)))];

    internal static (List<Clip> Songs, int Repeats, int Missing) PrepareSongs(
        (string File, int Song)[] requests, Func<string, int, Clip> read, HashSet<(string Hash, int Song)> used,
        int limit, bool skip, bool shuffle, CancellationToken token)
    {
        if (shuffle) Random.Shared.Shuffle(requests);
        List<Clip> ready = [];
        int repeats = 0, missing = 0;
        foreach (var (file, song) in requests)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var clip = read(file, song);
                if (song > 0 && clip.Song != song) { missing++; continue; }
                if (!used.Add((clip.Md5!, clip.Song)))
                {
                    repeats++;
                    if (skip) continue;
                }
                ready.Add(clip);
                if (ready.Count == limit) break;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            { missing++; }
        }
        return (ready, repeats, missing);
    }

    private HashSet<(string, int)> ExistingSongs() =>
        [.. _document.Mix.Tunes.Where(c => c.Md5 is not null).Select(c => (c.Md5!.ToLowerInvariant(), c.Song))];

    private async void AddMany(TuneItem[] items, bool timeline, int? index = null, double? start = null, int? lane = null)
    {
        long version = _document.Revision;
        var requests = SongRequests(items);
        var used = ExistingSongs();
        var result = await Task.Run(() => PrepareSongs(requests, _document.NewClip, used, 0, false, false, default));
        if (_closing || _document.Revision != version || _document.IsEditing)
        {
            if (!_closing) Say("Project changed. Add the songs again.");
            return;
        }
        bool first = _document.Mix.Clips.Count == 0;
        _document.AddPrepared(result.Songs, index, timeline, start, lane);
        if (_settings.Library.Unused) Search();
        if (timeline && first) Timeline.ZoomToFit();
        else if (timeline) ShowScroll();
        else MarkBlock(result.Songs.Select(c => c.Id));
        Say($"Added {result.Songs.Count} songs · {result.Repeats} repeats · {result.Missing} unavailable.");
    }

    private void BrowseBatch() => BrowseBatch(false);

    private async void BrowseBatch(bool whole)
    {
        TuneItem[] selected = MarkedSongs();
        var dialog = PanelWindow("Browse & mix", 604);
        static StackPanel Row(params Control[] parts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var part in parts) row.Children.Add(part);
            return row;
        }
        var scope = new ComboBox
        {
            Name = "BrowseScope", ItemsSource = new[] { $"Selected songs ({selected.Length})", "All matches · every page" },
            Width = 228, SelectedIndex = whole || selected.Length == 0 ? 1 : 0
        };
        var order = new ComboBox
        {
            Name = "BrowseOrder", Width = 164,
            ItemsSource = new[] { "Search order", "Title", "BPM", "Key", "Energy", "Rating", "Uses", "Last used" },
            SelectedIndex = (int)_settings.BrowserOrder
        };
        var desc = new CheckBox { Content = "Descending", IsChecked = _settings.BrowserDescending, IsEnabled = order.SelectedIndex > 0 };
        order.SelectionChanged += (_, _) => desc.IsEnabled = order.SelectedIndex > 0;
        var sort = new Button { Content = "Sort browser", Name = "SortBrowser" };
        var count = new TextBox { Name = "SongLimit", PlaceholderText = "Song limit · all", Width = 144, MaxLength = 6 };
        var random = new CheckBox { Name = "ShuffleSongs", Content = "Shuffle" };
        var skip = new CheckBox { Name = "SkipSongs", Content = "Skip repeats", IsChecked = true };
        var rating = new ComboBox
        {
            Name = "BatchRating", Width = 144, ItemsSource = new[] { "Keep rating", "No rating", "★", "★★", "★★★", "★★★★", "★★★★★" },
            SelectedIndex = 0
        };
        var tags = new TextBox { Name = "BatchTags", Width = 196, PlaceholderText = "Add tags, comma separated", MaxLength = 256 };
        var crate = new ComboBox
        {
            Name = "BatchCrate", Width = 178, ItemsSource = _settings.Collections.Where(c => c.Rule is null)
                .Select(c => c.Name).Prepend("Add to crate…").ToArray(), SelectedIndex = 0
        };
        var edit = new Button { Content = "Save details", Name = "EditSongs" };
        var add = new Button { Content = "To setlist", Name = "BatchAdd" };
        var mix = new Button { Content = "Auto-mix", Name = "BatchMix", Classes = { "accent" }, IsEnabled = _export is null };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 42,
            Text = "Unknown values sort last. Analyse the library first for tempo, key and energy. Repeats use SID contents and song number." };
        var controls = new StackPanel { Spacing = 9, Children =
        {
            new TextBlock { Text = "Selection and order", FontWeight = FontWeight.Bold },
            Row(scope, order, desc), Row(count, random, skip, sort),
            new TextBlock { Text = "Auto-mix appends to the setlist and uses your project settings. Existing timelines are reviewed before applying.",
                TextWrapping = TextWrapping.Wrap },
            new Separator(), new TextBlock { Text = "Edit details together", FontWeight = FontWeight.Bold },
            Row(rating, tags, crate),
            new TextBlock { Text = "Save details affects the chosen songs, including repeats. Existing tags and notes are kept.",
                TextWrapping = TextWrapping.Wrap }
        } };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children = { controls, note, DialogButtons(dialog, "Cancel", edit, add, mix) }
        } };
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        dialog.Closed += (_, _) => cts.Cancel();
        sort.Click += (_, _) =>
        {
            _settings.BrowserOrder = (BrowserOrder)order.SelectedIndex;
            _settings.BrowserDescending = desc.IsChecked == true;
            if (_settings.BrowserOrder != BrowserOrder.Relevance) FittingBox.IsChecked = false;
            dialog.Close();
            Search();
        };
        Button? confirmed = null;
        async Task Run(Button action)
        {
            bool details = action == edit;
            int limit = 0;
            if (!string.IsNullOrWhiteSpace(count.Text) && (!int.TryParse(count.Text, out limit) || limit <= 0))
            { note.Text = "Use a positive whole number for the limit or leave it blank."; return; }
            if (details && rating.SelectedIndex == 0 && string.IsNullOrWhiteSpace(tags.Text) && crate.SelectedIndex == 0)
            { note.Text = "Choose a rating, add tags or choose a crate first."; return; }
            var filter = new LibrarySearch(_settings, _document.Facts)
            { Order = (BrowserOrder)order.SelectedIndex, Descending = desc.IsChecked == true };
            string query = SearchBox.Text ?? "";
            bool all = scope.SelectedIndex == 1;
            if (all && _browser.IsBusy)
            { note.Text = "Waiting for all folders. Try again when indexing has finished."; return; }
            controls.IsEnabled = add.IsEnabled = edit.IsEnabled = mix.IsEnabled = false;
            try
            {
                note.Text = "Checking songs and repeated files…";
                var items = await Task.Run(() => all ? _browser.Find(query, filter, allPages: true, cancel: token).Items : filter.Sorted(selected, token), token);
                if (token.IsCancellationRequested || _closing) return;
                if (all && items.Count > LibrarySearch.BatchSize && limit == 0 && confirmed != action)
                {
                    confirmed = action;
                    note.Text = $"All {items.Count:N0} matches on all pages. Press {action.Content} again to continue or set a limit.";
                    return;
                }
                var requests = SongRequests(items);
                bool omit = !details && skip.IsChecked == true, shuffle = random.IsChecked == true;
                var existing = details ? [] : ExistingSongs();
                var result = await Task.Run(() => PrepareSongs(requests, _document.NewClip, existing,
                    limit, omit, shuffle, token), token);
                if (token.IsCancellationRequested || _closing) return;
                string status = $"{result.Songs.Count} songs · {result.Repeats} repeats · {result.Missing} unavailable";
                if (result.Songs.Count == 0) { note.Text = status + ". Check filters, files and repeat settings."; return; }
                if (details)
                {
                    string[] append = (tags.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    string? include = crate.SelectedIndex > 0 ? (string?)crate.SelectedItem : null;
                    var cards = new List<(Clip Clip, SongCard Card)>();
                    foreach (var c in result.Songs.DistinctBy(c => (c.Md5, c.Song)))
                    {
                        var old = _settings.Catalogue.Snapshot().Card(c.File, c.Song, c.Md5) ?? new(c.Song, c.SourceDefault);
                        string list = string.Join(", ", old.Tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                            .Union(append, StringComparer.OrdinalIgnoreCase));
                        if (list.Length > 4096) { note.Text = "The combined tags are too long."; return; }
                        cards.Add((c, old with
                        {
                            Stars = rating.SelectedIndex == 0 ? old.Stars : rating.SelectedIndex - 1, Tags = list,
                            Crates = include is null ? old.Crates : [.. (old.Crates ?? []).Union([include], StringComparer.OrdinalIgnoreCase)]
                        }));
                    }
                    foreach (var (c, card) in cards) _settings.UpdateCard(c.File, card, c.Md5);
                    foreach (var c in result.Songs) _settings.Catalogue.Observe(c.File, c.Md5!);
                    _settings.SaveLibrary();
                    Say(_settings.LibraryMessage ?? $"Updated {cards.Count} song cards · {result.Missing} unavailable.");
                    dialog.Close();
                    Search();
                }
                else
                {
                    _document.AddPrepared(result.Songs);
                    MarkBlock(result.Songs.Select(c => c.Id));
                    Say(status + (omit ? " · repeats skipped." : "."));
                    dialog.Close();
                    if (_settings.Library.Unused) Search();
                    if (action == mix) await MakeMix();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) when (PersonalLibrary.IsError(e)) { note.Text = e.Message; }
            finally
            {
                controls.IsEnabled = add.IsEnabled = edit.IsEnabled = true;
                mix.IsEnabled = _export is null;
            }
        }
        foreach (var action in new[] { edit, add, mix }) action.Click += async (_, _) => await Run(action);
        await dialog.ShowDialog(this);
    }
}
