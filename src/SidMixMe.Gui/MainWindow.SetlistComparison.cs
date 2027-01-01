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
            ItemsSource = new[] { "All entries", "Missing from A", "Missing from B", "Common tunes", "Different settings" }
        };
        filter.SelectedIndex = 0;
        var list = new ListBox { Name = "ListMatches", Height = 162, SelectionMode = SelectionMode.Multiple };
        var detail = Line();
        var count = Line();
        var name = new TextBox
        {
            Name = "MergedName", MaxLength = 64, Width = 208, PlaceholderText = "Name the merged list",
            Text = mix.AvailableName($"{a.Name} + {b.Name}")
        };
        var append = new Button { Content = "Add selected to A", IsEnabled = false };
        var merge = new Button { Content = "Merge as new", Classes = { "accent" }, IsEnabled = false };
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
                Row(filter, count), list, detail,
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                    "Ctrl or Shift selects multiple rows. Add copies only the selected entries missing from A. " +
                    "Merge keeps A’s order and settings, then appends all missing occurrences from B." },
                status, Row(name, append, merge, DialogButtons(dialog, "Cancel"))
            }
        }};
        SetlistComparison? comparison = null;
        CompareEntry[] rows = [];
        HashSet<int> Chosen() => list.SelectedItems?.OfType<CompareEntry>()
            .Where(r => r.Match.InA == null && r.Match.InB != null).Select(r => r.Match.InB!.Value).ToHashSet() ?? [];
        void Select()
        {
            var ids = Chosen();
            count.Text = ids.Count == 1 ? "1 missing entry selected" : $"{ids.Count} missing entries selected";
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
                4 => r.Match.Difference.Length != 0, _ => true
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
            string label = $"{where}   ·   {match.Status}   ·   {title} #{c.Song}{changes}";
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
                    $"{items.Count(m => m.InA == null)} only B   ·   {items.Count(m => m.Difference.Length != 0)} with different settings";
                status.Text = items.Any(m => !m.Verified) ? "Missing or changed files are unverified and kept separately." :
                    "Matches use the SID contents, subtune and occurrence. The timeline stays unchanged.";
                filter.IsEnabled = merge.IsEnabled = true;
                Filter();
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
                var merged = comparison.Merge(proposed, active, other);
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
        filter.SelectionChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => Select();
        append.Click += (_, _) => Commit(false);
        merge.Click += (_, _) => Commit(true);
        dialog.Closed += (_, _) => lifetime.Cancel();
        return await dialog.ShowDialog<string?>(owner);
    }
}
