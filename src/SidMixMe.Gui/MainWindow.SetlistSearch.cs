using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal static HashSet<string> RepeatedEntries((string Id, string File, int Song)[] entries,
        Func<string, string?> fingerprint, CancellationToken token, Dictionary<string, string>? copies = null)
    {
        Dictionary<string, string> files = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Dictionary<(string, int), string> first = [];
        HashSet<string> repeated = [];
        foreach (var (id, file, song) in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!files.TryGetValue(file, out string? key))
                files[file] = key = fingerprint(file) is { } hash ? "content:" + hash : "path:" + file;
            if (first.TryGetValue((key, song), out string? previous))
            {
                repeated.Add(previous);
                repeated.Add(id);
                if (copies != null) copies[id] = previous;
            }
            else first[(key, song)] = id;
        }
        return repeated;
    }

    private sealed record FoundEntry(string Id, string Text, string Detail)
    {
        public override string ToString() => Text;
    }

    internal async void FindListed()
    {
        if (_document.Mix.Setlist.Count == 0) { Say("Add tunes to the setlist first."); return; }
        var dialog = PanelWindow("Find in setlist", 670);
        using var work = new CancellationTokenSource();
        var token = work.Token;
        var query = new TextBox { Name = "FindEntry", PlaceholderText = "Title, composer, filename or #subtune", Width = 312 };
        var key = new TextBox { Name = "FindKey", PlaceholderText = "Key", Width = 76 };
        TextBox Bpm(string label) => new() { PlaceholderText = label, Width = 90, MaxLength = 5 };
        var min = Bpm("Min BPM");
        var max = Bpm("Max BPM");
        CheckBox Option(string label, string name) => new() { Content = label, Name = name };
        var repeated = Option("Duplicates", "FindRepeated");
        var pending = Option("Unanalysed", "FindPending");
        var warnings = Option("Warnings", "FindWarning");
        var locked = Option("Locked", "FindLocked");
        var must = Option("Must Play", "FindMustPlay");
        var samples = Option("DJ samples", "FindSamples");
        CheckBox[] flags = [repeated, pending, warnings, locked, must, samples];
        var hits = new ListBox { Name = "SetlistResults", Height = 190 };
        var status = new TextBlock { Foreground = Brush.Parse(Colours.Accent), TextWrapping = TextWrapping.Wrap };
        var detail = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var jump = new Button { Content = "Go to entry", Classes = { "accent" }, IsDefault = true };
        var reset = new Button { Content = "Reset" };
        var select = new Button { Content = "Select matches" };
        var remove = new Button { Content = "Remove repeats…", IsVisible = false };
        bool verifying = false;
        const string confirmText = "Keep the first occurrence, pins, locks and Must Play. Remove other repeats in these results?";
        Dictionary<string, string> originals = [];
        string[] matching = [], removable = [], confirmed = [];
        long revision = _document.Revision;
        var entries = _document.Mix.Setlist.ToArray();
        HashSet<string>? duplicates = null;
        bool scanning = false, clearing = false;
        string? failure = null;
        var hostIds = _document.Mix.Clips.Where(c => c.Sample != null).Select(c => c.Sample!.HostId).ToHashSet();
        var hosts = _document.Mix.Decks.Where(c => hostIds.Contains(c.Id)).Select(c => c.SourceId).ToHashSet();
        void Details()
        {
            var row = hits.SelectedItem as FoundEntry;
            detail.Text = row?.Detail ?? "";
            ToolTip.SetTip(detail, detail.Text);
            jump.IsEnabled = row != null;
        }
        void Refresh()
        {
            if (clearing || token.IsCancellationRequested) return;
            if (repeated.IsChecked == true && duplicates == null && !scanning && failure == null) Scan();
            string[] words = (query.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string scale = key.Text?.Trim() ?? "";
            string? previous = (hits.SelectedItem as FoundEntry)?.Id ?? Listed?.Id;
            static double Limit(TextBox box, double fallback) => string.IsNullOrWhiteSpace(box.Text) ? fallback :
                double.TryParse(box.Text.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out double n) ? n : -1;
            double lo = Limit(min, 0), hi = Limit(max, double.MaxValue);
            bool valid = lo >= 0 && hi >= lo;
            List<FoundEntry> rows = [];
            if (valid)
                foreach (var (index, c) in entries.Index())
                {
                    var link = _links.Entries.GetValueOrDefault(c.Id);
                    bool warning = link?.Warning != null || index > 0 && index <= _estimate.Transitions.Length &&
                        _estimate.Transitions[index - 1].Score < 45;
                    if ((lo > 0 || hi < double.MaxValue) && !(c.Bpm >= lo && c.Bpm <= hi) ||
                        scale.Length != 0 && !scale.Equals(c.Key, StringComparison.OrdinalIgnoreCase) ||
                        repeated.IsChecked == true && duplicates?.Contains(c.Id) != true ||
                        pending.IsChecked == true && c.Analysis != null ||
                        warnings.IsChecked == true && !warning ||
                        locked.IsChecked == true && link?.Locked != true && !c.Locked && !c.LockTransition ||
                        must.IsChecked == true && !c.HasHighlights ||
                        samples.IsChecked == true && !hosts.Contains(c.Id)) continue;
                    string search = $"{c.Title} {c.Author} {Path.GetFileName(c.File)}";
                    if (!words.All(w => w.StartsWith('#') && int.TryParse(w.AsSpan(1), out var song) ?
                        song == c.Song : search.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                    string tempo = c.Bpm is { } bpm ? $"{bpm:0.#} BPM" : "—";
                    string author = string.IsNullOrWhiteSpace(c.Author) ? "" : $"   ·   {c.Author}";
                    rows.Add(new(c.Id, $"{index + 1}.   {c.Title}   #{c.Song}{author}   ·   {tempo}  {c.Key}",
                        $"{(warning ? "Warning · " : "")}{(duplicates?.Contains(c.Id) == true ? "Repeated · " : "")}{c.File}"));
                }
            matching = [.. rows.Select(r => r.Id)];
            select.IsEnabled = matching.Length != 0;
            remove.IsVisible = repeated.IsChecked == true;
            if (remove.IsVisible && duplicates != null)
            {
                var wanted = matching.ToHashSet();
                removable = [.. entries.Where(c => wanted.Contains(c.Id) && originals.ContainsKey(c.Id)
                    && !c.Pinned && !c.HasHighlights && !c.Locked && !c.LockTransition &&
                    _links.Entries.GetValueOrDefault(c.Id)?.Locked != true).Select(c => c.Id)];
            }
            else removable = [];
            // New analysis can refresh rows while the user confirms. Reset
            // confirmation only when the proposed removal actually changes.
            if (!confirmed.SequenceEqual(removable)) confirmed = [];
            remove.IsEnabled = removable.Length > 0 && !verifying;
            remove.Content = confirmed.Length == 0 ? "Remove repeats…" : $"Remove {confirmed.Length}";
            hits.ItemsSource = rows;
            hits.SelectedItem = rows.Find(r => r.Id == previous) ?? rows.FirstOrDefault();
            status.Text = !valid ? "Use a valid BPM range." : repeated.IsChecked == true && duplicates == null ?
                failure ?? "Checking SID contents and subtunes…" : $"{rows.Count} of {entries.Length} entries   ·   Double-click to reveal this occurrence in the setlist.";
            if (confirmed.Length != 0) status.Text = confirmText;
            Details();
        }
        async void Scan()
        {
            scanning = true;
            var files = entries.Select(c => (c.Id, c.File, c.Song)).ToArray();
            try
            {
                duplicates = await Task.Run(() =>
                {
                    var index = ContentIndex.Current;
                    var found = RepeatedEntries(files, index.Fingerprint, token, originals);
                    index.Flush();
                    return found;
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { failure = ex.Message; }
            finally { scanning = false; }
            Refresh();
        }
        void Accept()
        {
            if (hits.SelectedItem is FoundEntry hit) dialog.Close(new[] { hit.Id });
        }
        hits.SelectionChanged += (_, _) => Details();
        hits.DoubleTapped += (_, _) => Accept();
        jump.Click += (_, _) => Accept();
        select.Click += (_, _) => dialog.Close(matching);
        remove.Click += async (_, _) =>
        {
            if (confirmed.Length == 0)
            {
                confirmed = removable;
                remove.Content = $"Remove {confirmed.Length}";
                status.Text = confirmText;
                return;
            }
            var drop = confirmed;
            var files = entries.DistinctBy(c => c.Id).ToDictionary(c => c.Id, c => c.File);
            verifying = true;
            remove.IsEnabled = false;
            // An index hit is only a hint. Check the original and the copy
            // again before a destructive edit, even for equal timestamps.
            bool valid = await Task.Run(() =>
            {
                Dictionary<string, string?> verified = [];
                string? Verify(string file)
                {
                    if (!verified.TryGetValue(file, out string? hash)) verified[file] = hash = MixFile.Md5Of(file);
                    return hash;
                }
                return drop.All(id => !token.IsCancellationRequested && Verify(files[id]) is { } hash && hash == Verify(files[originals[id]]));
            });
            verifying = false;
            if (token.IsCancellationRequested) return;
            if (drop != confirmed) { Refresh(); return; }
            if (!valid)
            {
                status.Text = "One or more sources changed or are unavailable. No entries removed.";
                return;
            }
            dialog.Close(Array.Empty<string>());
        };
        foreach (var field in new[] { query, key, min, max }) field.TextChanged += (_, _) => Refresh();
        foreach (var flag in flags) flag.IsCheckedChanged += (_, _) => Refresh();
        reset.Click += (_, _) =>
        {
            clearing = true;
            query.Text = key.Text = min.Text = max.Text = "";
            foreach (var flag in flags) flag.IsChecked = false;
            clearing = false;
            Refresh();
            query.Focus();
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { query, min, max, key } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { repeated, pending, warnings } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { locked, must, samples } },
                hits, detail, status, DialogButtons(dialog, "Cancel", reset, select, remove, jump)
            }
        }};
        dialog.Opened += (_, _) => { Refresh(); query.Focus(); };
        dialog.Closed += (_, _) => work.Cancel();
        _document.Changed += Refresh;
        string[]? ids;
        try { ids = await dialog.ShowDialog<string[]?>(this); }
        finally { _document.Changed -= Refresh; }
        if (ids == null) return;
        if (_document.Revision != revision) { Say("The project changed. Please run the search again."); return; }
        if (ids.Length == 0)
        {
            var drop = confirmed.ToHashSet();
            _document.Edit(() => _document.Mix.Setlist.RemoveAll(c => drop.Contains(c.Id)), "Remove repeated setlist entries");
            Say($"Removed {drop.Count} repeats from the setlist. Timeline clips and files were kept.");
            return;
        }
        MarkBlock(ids, focus: true);
    }
}
