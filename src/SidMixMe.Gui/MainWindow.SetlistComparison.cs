using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private sealed record CompareEntry(SetlistMatch Match, string Text, string Detail)
    {
        public override string ToString() => Text;
    }

    private async Task<string?> CompareSetlists(Window owner, NamedSetlist active, NamedSetlist other)
    {
        var mix = _document.Mix;
        long revision = _document.Revision;
        var options = _document.Options;
        var a = active.Copy();
        var b = other.Copy();
        var dialog = PanelWindow("Compare setlists", 728);
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        static TextBlock Line(string? text = null) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        var first = Line($"A  ·  {a.Name}");
        var second = Line($"B  ·  {b.Name}");
        var summary = Line("Comparing SID contents and estimating mix times…");
        summary.Foreground = Brush.Parse(Colours.Accent);
        var filter = new ComboBox
        {
            Name = "ListFilter", Width = 198, IsEnabled = false,
            ItemsSource = new[] { "All entries", "Missing from A", "Missing from B", "Common tunes", "Different settings", "Changed order" }
        };
        filter.SelectedIndex = 0;
        var list = new ListBox { Name = "ListMatches", Height = 129, SelectionMode = SelectionMode.Multiple };
        var detail = Line();
        var count = Line();
        var name = new TextBox
        {
            Name = "MergedName", MaxLength = 64, Width = 208, PlaceholderText = "Name the merged list",
            Text = mix.AvailableName($"{a.Name} + {b.Name}")
        };
        var append = new Button { Content = "Add selected to A", IsEnabled = false };
        var merge = new Button { Content = "Merge as new", Classes = { "accent" }, IsEnabled = false };
        var order = new ComboBox
        {
            Name = "MergeOrder", Width = 152, ItemsSource = new[] { "A order first", "B order first" }, SelectedIndex = 0
        };
        var settings = new Button { Content = "Choose fields…", IsEnabled = false };
        var preview = Line();
        preview.Name = "MergePreview";
        preview.Foreground = Brush.Parse(Colours.Accent);
        Dictionary<int, SetlistFields> choices = [];
        CancellationTokenSource? measuring = null;
        var status = Line();
        status.Foreground = Brush.Parse(Colours.Warning);
        static StackPanel Row(params Control[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var item in items) row.Children.Add(item);
            return row;
        }
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 7, Children =
            {
                first, second, summary,
                Row(filter, order, settings, count), list, detail, preview,
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                    "Choose fields for a common occurrence. Merge keeps both lists and appends unmatched entries. " +
                    "Add copies only the selected missing entries into A." },
                status, Row(name, append, merge, DialogButtons(dialog, "Cancel"))
            }
        }};
        SetlistComparison? comparison = null;
        CompareEntry[] rows = [];
        async void Estimate()
        {
            if (comparison == null || token.IsCancellationRequested) return;
            measuring?.Cancel();
            using var work = measuring = CancellationTokenSource.CreateLinkedTokenSource(token);
            var fields = new Dictionary<int, SetlistFields>(choices);
            bool useB = order.SelectedIndex == 1;
            var diff = comparison;
            preview.Text = "Estimating the combined setlist…";
            try
            {
                var message = await Task.Run(() =>
                {
                    var merged = diff.Merge("", a, b, fields, useB);
                    var estimate = AutoMix.Estimate(merged.Tunes, options, work.Token);
                    var edges = estimate.Transitions;
                    var fit = edges.Length == 0 ? "" : $"   ·   mean fit {edges.Average(e => e.Score):0}/100   ·   lowest {edges.Min(e => e.Score)}/100";
                    return $"Merged   ·   {merged.Tunes.Count} tunes   ·   ≈{TimelineView.Clock(estimate.Seconds, false)}{fit}   ·   Overrides {fields.Count}";
                }, work.Token);
                if (!work.IsCancellationRequested) preview.Text = message;
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex) { if (!work.IsCancellationRequested) preview.Text = $"Estimate unavailable · {ex.Message}"; }
            finally { if (measuring == work) measuring = null; }
        }
        HashSet<int> Chosen() => list.SelectedItems?.OfType<CompareEntry>()
            .Where(r => r.Match.InA == null && r.Match.InB != null).Select(r => r.Match.InB!.Value).ToHashSet() ?? [];
        void Select()
        {
            var ids = Chosen();
            settings.IsEnabled = list.SelectedItem is CompareEntry { Match: { InA: not null, InB: not null, Verified: true } };
            count.Text = ids.Count == 0 ? "" : $"{ids.Count} missing selected";
            append.IsEnabled = ids.Count > 0;
            detail.Text = (list.SelectedItem as CompareEntry)?.Detail;
            ToolTip.SetTip(detail, detail.Text);
        }
        void Filter()
        {
            list.ItemsSource = rows.Where(r => filter.SelectedIndex switch
            {
                1 => r.Match.InA == null, 2 => r.Match.InB == null,
                3 => r.Match.InA != null && r.Match.InB != null,
                4 => r.Match.Difference.Length != 0, 5 => r.Match.Moved, _ => true
            }).ToArray();
            list.SelectedIndex = list.ItemCount == 0 ? -1 : 0;
            Select();
        }
        string Describe(Clip c)
        {
            var length = c.MaxSeconds switch { null => "default length", 0 => "whole tune", int n => $"{n} s" };
            int limit = c.TempoLimit ?? options.MaxTempoPercent;
            string cap = c.ProtectTempo ? "protected tempo" : c.Directional?.Describe(limit)
                ?? (limit == 0 ? "unlimited tempo" : $"±{limit}%");
            return $"{length}, {cap}, {(c.Pinned ? "pinned" : "unpinned")}, {(c.SkipLeveling ? "own level" : "auto level")}";
        }
        CompareEntry Show(SetlistMatch match)
        {
            var l = match.InA is int i ? a.Tunes[i] : null;
            var r = match.InB is int j ? b.Tunes[j] : null;
            var c = l ?? r!;
            string where = string.Join(" / ", new[] { l != null ? $"A {match.InA + 1}" : null, r != null ? $"B {match.InB + 1}" : null }.OfType<string>());
            string title = string.IsNullOrWhiteSpace(c.Title) ? Path.GetFileName(c.File) : c.Title;
            string changes = match.Difference.Length > 0 ? $"   ·   {match.Difference}" : "";
            string taken = match.InB is int index && choices.TryGetValue(index, out var fromB) ? $"   ·   B → {fromB}" : "";
            string label = $"{where}   ·   {(match.Moved ? "↕ " : "")}{match.Status}   ·   {title} #{c.Song}{taken}{changes}";
            string info = l != null && r != null ? $"A   {Describe(l)}    ·    B   {Describe(r)}{changes}" : $"{Describe(c)}   ·   {c.File}";
            return new(match, label, info);
        }
        string Duration(string side, NamedSetlist set)
        {
            string estimate;
            try { estimate = "≈" + TimelineView.Clock(AutoMix.Estimate(set.Tunes, options, token).Seconds, false); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
            { estimate = "unavailable"; }
            return $"{side}   ·   {set.Tunes.Count} tunes   ·   source {TimelineView.Clock(set.Tunes.Sum(c => c.Length), false)}   ·   mix {estimate}   ·   {set.Name}";
        }
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var result = await Task.Run(() =>
                {
                    var diff = SetlistComparison.Between(a, b, token);
                    return (diff, entries: diff.Rows.Select(Show).ToArray(), left: Duration("A", a), right: Duration("B", b));
                }, token);
                if (token.IsCancellationRequested) return;
                comparison = result.diff;
                rows = result.entries;
                first.Text = result.left;
                second.Text = result.right;
                ToolTip.SetTip(first, first.Text);
                ToolTip.SetTip(second, second.Text);
                var items = comparison.Rows;
                summary.Text = $"{items.Count(m => m.InA != null && m.InB != null)} common   ·   {items.Count(m => m.InB == null)} only A   ·   " +
                    $"{items.Count(m => m.InA == null)} only B   ·   {items.Count(m => m.Difference.Length != 0)} different   ·   {items.Count(m => m.Moved)} moved";
                status.Text = items.Any(m => !m.Verified) ? "Missing or changed files are unverified and kept separately." :
                    "Matches use the SID contents, subtune and occurrence. The timeline stays unchanged.";
                filter.IsEnabled = merge.IsEnabled = true;
                Filter();
                Estimate();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) summary.Text = ex.Message; }
        };
        void Commit(bool create)
        {
            if (comparison == null) return;
            if (mix != _document.Mix || revision != _document.Revision)
            { status.Text = "The project changed. Please compare again."; return; }
            if (create)
            {
                var proposed = name.Text?.Trim() ?? "";
                try { mix.CheckName(proposed); }
                catch (ArgumentException ex) { status.Text = ex.Message; return; }
                var merged = comparison.Merge(proposed, a, b, choices, order.SelectedIndex == 1);
                _document.ChangeActiveList(() => mix.AddList(merged), "Merge setlists");
                dialog.Close($"Created {proposed} with {merged.Tunes.Count} tunes. Both originals were kept.");
            }
            else
            {
                var add = comparison.MissingFromA(other, Chosen()).ToList();
                if (add.Count == 0) return;
                _document.ChangeActiveList(() => active.Tunes.AddRange(add), "Add missing setlist entries");
                dialog.Close($"Added {add.Count} tunes from {other.Name} to {active.Name}.");
            }
        }
        settings.Click += async (_, _) =>
        {
            if (list.SelectedItem is not CompareEntry { Match: { InA: int ai, InB: int bi, Verified: true } } || comparison == null) return;
            if (await ChooseMergeFields(dialog, a.Tunes[ai], b.Tunes[bi], ai, bi, choices.GetValueOrDefault(bi)) is not { } fields) return;
            if (fields == SetlistFields.None) choices.Remove(bi);
            else choices[bi] = fields;
            int index = list.SelectedIndex;
            rows = comparison.Rows.Select(Show).ToArray();
            Filter();
            list.SelectedIndex = index;
            list.ScrollIntoView(index);
            Estimate();
        };
        order.SelectionChanged += (_, _) => Estimate();
        filter.SelectionChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => Select();
        append.Click += (_, _) => Commit(false);
        merge.Click += (_, _) => Commit(true);
        dialog.Closed += (_, _) => lifetime.Cancel();
        return await dialog.ShowDialog<string?>(owner);
    }

    private Task<SetlistFields?> ChooseMergeFields(Window owner, Clip a, Clip b, int ai, int bi, SetlistFields current)
    {
        var dialog = PanelWindow("Fields from B", 655);
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        body.Children.Add(new TextBlock { Text = $"{a.Title}  #{a.Song}   ·   select values from B, keep the rest from A",
            FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var boxes = new Dictionary<SetlistFields, CheckBox>();
        void Row(SetlistFields part, string title, Func<Clip, string> describe)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("182,*,*"), ColumnSpacing = 8 };
            if (part != SetlistFields.None)
            {
                var box = boxes[part] = new CheckBox { Content = title, Name = "FromB" + part, IsChecked = current.HasFlag(part) };
                row.Children.Add(box);
            }
            foreach (var clip in new[] { a, b })
            {
                string text = part == SetlistFields.None ? (clip == a ? $"A   ·   {ai + 1}" : $"B   ·   {bi + 1}") : describe(clip);
                var value = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, [Grid.ColumnProperty] = clip == a ? 1 : 2 };
                ToolTip.SetTip(value, text);
                row.Children.Add(value);
            }
            body.Children.Add(row);
        }
        Row(SetlistFields.None, "", _ => "");
        Row(SetlistFields.TempoLimits, "Tempo limits", c => c.ProtectTempo ? "Original protected" :
            $"{(c.Directional?.Down?.ToString("0'%'") ?? Inherited(c))} slower / {(c.Directional?.Up?.ToString("0'%'") ?? Inherited(c))} faster");
        static string Inherited(Clip c) => c.TempoLimit switch { null => "default", 0 => "∞", int cap => $"{cap}%" };
        Row(SetlistFields.Cues, "Cues & hot cues", c => string.Join(", ", c.Cues.Select(x => $"{x:0.##} s")
            .Concat((c.HotCues ?? []).Select(x => $"{x.Name} {x.At:0.##} s")).DefaultIfEmpty("None")));
        Row(SetlistFields.Level, "Volume & matching", c => $"{c.Gain:P0} · {(c.SkipLeveling ? "manual" : "auto")} · {c.Volume.Points.Count} points");
        Row(SetlistFields.LengthAndPin, "Duration & pin", c => (c.MaxSeconds switch { null => "Default", 0 => "Whole", int n => $"{n} s" }) +
            (c.Pinned ? " · pinned" : " · free"));
        Row(SetlistFields.All, "Entire entry", c => Path.GetFileName(c.File));
        void State()
        {
            foreach (var (part, box) in boxes)
                if (part != SetlistFields.All) box.IsEnabled = boxes[SetlistFields.All].IsChecked != true;
        }
        boxes[SetlistFields.All].IsCheckedChanged += (_, _) => State();
        State();
        body.Children.Add(new TextBlock { Text = "Entire entry also takes B’s source path, grid, sound, locks and transition. Protecting the original tempo removes speed edits.", TextWrapping = TextWrapping.Wrap });
        var use = new Button { Content = "Use choices", Classes = { "accent" } };
        use.Click += (_, _) => dialog.Close((SetlistFields?)(boxes[SetlistFields.All].IsChecked == true ? SetlistFields.All :
            boxes.Where(p => p.Value.IsChecked == true).Aggregate(SetlistFields.None, (fields, p) => fields | p.Key)));
        body.Children.Add(DialogButtons(dialog, "Cancel", use));
        dialog.Content = new ScrollViewer { Content = body };
        return dialog.ShowDialog<SetlistFields?>(owner);
    }
}
