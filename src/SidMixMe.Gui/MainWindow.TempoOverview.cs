using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async void ShowTempoOverview()
    {
        if (!_document.Mix.Decks.Any()) { Say("Add tunes to the timeline first."); return; }
        var dialog = PanelWindow("Tempo overview", 800);
        var list = new ListBox { Name = "TempoRows", Height = 122 };
        var graph = new TempoGraph { Name = "TempoGraph", Height = 48, ClipToBounds = true };
        var detail = new TextBlock { Name = "LiveSectionBpm", Foreground = Brush.Parse(Colours.Accent), TextTrimming = TextTrimming.CharacterEllipsis };
        var restore = new Button { Content = "Reset base" };
        var clear = new Button { Content = "Remove tempo changes" };
        var protect = new Button { Content = "Protect original" };
        var all = new Button { Content = "Clear tempo on all tunes" };
        ToolTip.SetTip(graph, "Click to seek. Grey = original, dashed = base, blue = playback, amber = automatic glide.");
        ToolTip.SetTip(restore, "Restore original base tempo and realign automatic transitions (R).");
        ToolTip.SetTip(clear, "Remove all tempo changes in this tune, including automatic glides.");
        ToolTip.SetTip(protect, "Preserve the original tempo in future updates too.");
        var parts = new ComboBox { Name = "TempoPart", Width = 104, ItemsSource = new[] { "Entry", "Main", "Exit" }, SelectedIndex = 1 };
        var value = new TextBox { Name = "SectionBpm", Width = 86, MaxLength = 8 };
        var down = new TextBox { Name = "MaxSlower", Width = 62, PlaceholderText = "Auto", MaxLength = 2 };
        var up = new TextBox { Name = "MaxFaster", Width = 62, PlaceholderText = "Auto", MaxLength = 2 };
        var save = new Button { Content = "Set BPM", Classes = { "accent" } };
        var reset = new Button { Content = "Original in section" };
        var curve = new Button { Content = "Edit curve…" };
        var limits = new Button { Content = "Apply limits" };
        var reveal = new Button { Content = "Show on timeline" };
        var why = new TextBlock { Name = "TempoReason", TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var feedback = new TextBlock { Foreground = Brush.Parse(Colours.Warning), TextWrapping = TextWrapping.Wrap };
        var mix = _document.Mix;
        Clip[] clips = [];
        var rowNumbers = new Dictionary<Clip, int>();
        bool refreshing = false;
        Clip? Picked() => (uint)list.SelectedIndex < clips.Length ? clips[list.SelectedIndex] : null;
        static string Number(double? bpm) => bpm is double n ? $"{n:0.##}" : "—";
        static TextBlock Text(string text, string colour = Colours.Text) => new()
        {
            Text = text, Foreground = Brush.Parse(colour), TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        static StackPanel Line(params Control[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var item in items) row.Children.Add(item);
            return row;
        }
        static Grid Cells(params TextBlock[] items)
        {
            var grid = new Grid { ColumnDefinitions = new("173,80,74,78,78,78,125"), ColumnSpacing = 6 };
            for (int i = 0; i < items.Length; i++)
            {
                Grid.SetColumn(items[i], i);
                grid.Children.Add(items[i]);
            }
            return grid;
        }

        void UpdateRow(Grid grid, Clip c)
        {
            // Reuse the cells. A virtualized list creates controls only for
            // the visible items. Redraw only values changed by this edit.
            int i = rowNumbers[c];
            var map = new TimeMap(c.Speed, c.Tempo);
            void Put(int index, string text, string colour = Colours.Soft, string? tip = null)
            {
                var cell = (TextBlock)grid.Children[index];
                if (cell.Text == text && (string?)cell.Tag == tip) return;
                cell.Text = text;
                cell.Tag = tip;
                cell.Foreground = Brush.Parse(colour);
                ToolTip.SetTip(cell, tip);
            }
            void At(int part)
            {
                var reading = TempoReading.At(c, TempoOverview.Position(c, part), map);
                var delta = Math.Abs(reading.Factor - 1);
                Put(3 + part, Number(reading.Current), delta > 0.12 ? Colours.Bad :
                    delta > 0.06 ? Colours.Warning : delta > 0.0001 ? Colours.Accent : Colours.Text,
                    $"{reading.Factor - 1:+0.0%;-0.0%;0%} · {reading.Cause}");
            }
            int cap = c.TempoLimit ?? _document.Options.MaxTempoPercent;
            Put(0, $"{i+1}   {c.Title}", Colours.Text);
            Put(1, Number(c.Bpm));
            Put(2, Number(c.Bpm * c.Speed));
            for (int part = 0; part < 3; part++) At(part);
            Put(6, c.ProtectTempo ? "Protected" :
                c.Directional?.Describe(cap) ?? (cap > 0 ? $"±{cap}%" : "Unlimited"));
        }

        list.ItemTemplate = new FuncDataTemplate<Clip>((clip, _) =>
        {
            var cells = Cells(Text(""), Text(""), Text(""), Text(""), Text(""), Text(""), Text(""));
            if (clip != null) { cells.Tag = clip; UpdateRow(cells, clip); }
            return cells;
        });

        void ReadCursor()
        {
            if (Picked() is not { } c) return;
            var at = MixDocument.PositionIn(c, _cursor);
            var position = at ?? TempoOverview.Position(c, parts.SelectedIndex);
            var r = TempoReading.At(c, position);
            string origin = at.HasValue ? "Playhead" : "Section";
            detail.Text = $"{origin}  {TimelineView.Clock(position, true)}    ·    Original  {Number(r.Original)}    Base  {Number(r.Base)}    Playback  {Number(r.Current)} BPM    ·    {r.Cause}";
            double x = at.HasValue ? _cursor : MixDocument.PlaceOf(c, position);
            if (Math.Abs(graph.At - x) > 0.0001) { graph.At = x; graph.InvalidateVisual(); }
        }

        void FocusPart()
        {
            if (Picked() is not { } c) return;
            int part = parts.SelectedIndex;
            var (a, b) = TempoOverview.Section(c, part);
            var r = TempoReading.At(c, TempoOverview.Position(c, part));
            value.Text = r.Current.HasValue ? Number(r.Current) : "";
            bool locked = Blend.Protected(mix).Contains(c);
            bool editable = !c.ProtectTempo && !locked;
            protect.Content = c.ProtectTempo ? "Allow tempo edits" : "Protect original";
            protect.IsEnabled = !locked;
            curve.IsEnabled = clear.IsEnabled = restore.IsEnabled = editable;
            ReadCursor();
            save.IsEnabled = value.IsEnabled = editable && r.Original.HasValue;
            reset.IsEnabled = limits.IsEnabled = down.IsEnabled = up.IsEnabled = editable;
            string neighbour = part == 0 && c.FadeIn != null && list.SelectedIndex > 0 ?
                $"from {clips[list.SelectedIndex - 1].Title}" : part == 2 && c.FadeOut != null && list.SelectedIndex + 1 < clips.Length ?
                $"into {clips[list.SelectedIndex + 1].Title}" : "";
            why.Text = !editable ? (locked ? "Locked tune or transition. Unlock it first." : "Tempo protected. Choose Allow tempo edits to unlock.") :
                $"{TimelineView.Clock(a, true)} – {TimelineView.Clock(b, true)}   ·   {r.Cause} {neighbour}   ·   {r.Factor - 1:+0.0%;-0.0%;0%}";
        }

        void Choose()
        {
            if (Picked() is not { } c) return;
            down.Text = c.Directional?.Down?.ToString() ?? "";
            up.Text = c.Directional?.Up?.ToString() ?? "";
            feedback.Text = "";
            graph.Update(c);
            FocusPart();
        }

        void Refresh(Clip? current)
        {
            refreshing = true;
            try
            {
                var ordered = mix.Decks.OrderBy(c => c.Start).ToArray();
                if (!clips.SequenceEqual(ordered))
                {
                    clips = ordered;
                    rowNumbers.Clear();
                    for (int i = 0; i < clips.Length; i++) rowNumbers[clips[i]] = i;
                    list.ItemsSource = clips;
                    list.SelectedIndex = current != null ? rowNumbers.GetValueOrDefault(current, 0) : 0;
                    list.ScrollIntoView(list.SelectedIndex);
                }
                else
                {
                    foreach (var grid in list.GetVisualDescendants().OfType<Grid>())
                        if (grid.Tag is Clip c) UpdateRow(grid, c);
                }
            }
            finally { refreshing = false; }
            Choose();
        }

        void Edit(bool restore)
        {
            if (Picked() is not { } c) return;
            double n = 0;
            if (!restore && !double.TryParse(value.Text?.Trim().Replace(',', '.'),
                System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out n))
            { feedback.Text = "Enter a BPM value."; return; }
            bool changed = false;
            _document.Edit(() => changed = TempoOverview.Set(mix, c, parts.SelectedIndex, restore ? null : n, _document.Options.Blend),
                restore ? "Original section tempo" : "Change section tempo");
            Refresh(c);
            feedback.Text = changed ? "Applied to the timeline. Undo with Ctrl+Z after closing." : "Choose 50–200% of the original BPM.";
        }
        limits.Click += (_, _) =>
        {
            if (Picked() is not { } c) return;
            static int? Read(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null :
                int.TryParse(box.Text, out int n) && n is >= 0 and <= 99 ? n : -1;
            var lower = Read(down);
            var upper = Read(up);
            if (lower == -1 || upper == -1) { feedback.Text = "Use percentages from 0 to 99, or leave blank."; return; }
            TempoBounds? bounds = lower == null && upper == null ? null : new(lower, upper);
            _document.Edit(() =>
            {
                Blend.SetTempoPolicy(mix, c, false, c.TempoLimit, _document.Options.Blend, bounds);
                if (c.SourceId is { } id && mix.Setlist.Find(e => e.Id == id && e.File == c.File && e.Song == c.Song) is { } source)
                {
                    source.Directional = bounds;
                    if (mix.AppliedSetlist?.Choices.GetValueOrDefault(id) is { } used)
                        mix.AppliedSetlist.Choices[id] = used with { Directional = bounds };
                }
            }, "Automatic tempo limits");
            Refresh(c);
            feedback.Text = "Automatic limits applied. Manual points retain their values.";
        };
        graph.Seek = seconds => { Seek(seconds); ReadCursor(); };
        restore.Click += (_, _) => Reset(false);
        clear.Click += (_, _) => Reset(true);
        void Reset(bool curves)
        {
            if (Picked() is not { } c) return;
            _document.ResetTempo(c, curves);
            Refresh(c);
            feedback.Text = curves ? "Original tempo throughout this tune. Ctrl+Z after closing." :
                "Original base restored. Automatic transitions may still change playback speed.";
        }
        protect.Click += (_, _) =>
        {
            if (Picked() is not { } c) return;
            bool enable = !c.ProtectTempo;
            _document.Edit(() =>
            {
                Blend.SetTempoPolicy(mix, c, enable, c.TempoLimit, _document.Options.Blend, c.Directional);
                if (c.SourceId is { } id && mix.Setlist.Find(e => e.Id == id && e.File == c.File && e.Song == c.Song) is { } linked)
                {
                    Blend.SetTempoPolicy(mix, linked, enable, linked.TempoLimit, _document.Options.Blend, linked.Directional);
                    if (mix.AppliedSetlist?.Choices.GetValueOrDefault(id) is { } used)
                        mix.AppliedSetlist.Choices[id] = used with { ProtectTempo = enable ? true : null };
                }
            }, "Protect original tempo");
            Refresh(c);
        };
        all.Click += (_, _) =>
        {
            dialog.Close();
            ResetProjectTempo(true);
        };
        save.Click += (_, _) => Edit(false);
        reset.Click += (_, _) => Edit(true);
        parts.SelectionChanged += (_, _) => FocusPart();
        list.SelectionChanged += (_, _) => { if (!refreshing) Choose(); };
        curve.Click += async (_, _) =>
        {
            if (Picked() is { } c && await EditTempoCurve(dialog, c))
            {
                Refresh(c);
                feedback.Text = "Curve applied. Undo with Ctrl+Z after closing.";
            }
        };
        reveal.Click += (_, _) =>
        {
            if (Picked() is not { } c) return;
            dialog.Close();
            _document.Select(c);
            Seek(MixDocument.PlaceOf(c, TempoOverview.Position(c, parts.SelectedIndex)));
        };
        var head = Cells(Text("Tune"), Text("Original"), Text("Base"), Text("Entry"), Text("Main"), Text("Exit"), Text("Auto limits"));
        head.Margin = new Thickness(12, 0, 0, 0);
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 6, Children =
            {
                Text("BPM   ·   Grey = original, dashed = base, blue = playback, amber = automatic glide. Click the graph to seek.", Colours.Soft),
                head, list, detail, graph, why, Line(parts, value, Text("BPM"), save, reset, curve),
                Line(restore, clear, protect, all),
                Line(Text("Slower up to"), down, Text("%    Faster up to"), up, Text("%"), limits,
                     Text("Blank inherits the current limit", Colours.Soft)),
                feedback, DialogButtons(dialog, "Close", reveal)
            }
        }};
        Refresh(_document.Selected);
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        double last = _cursor;
        timer.Tick += (_, _) =>
        {
            if (_cursor == last || dialog.OwnedWindows.Count > 0) return;
            last = _cursor;
            ReadCursor();
        };
        timer.Start();
        try { await dialog.ShowDialog(this); }
        finally { timer.Stop(); }
    }
}
