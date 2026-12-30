using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private AutomationPattern? _clipboard;

    private Action ShowPatterns(Clip clip, double cursor) => () => ShowPatternEditor(clip, cursor);

    private async void ShowPatternEditor(Clip clip, double cursor)
    {
        using var session = new DraftLoop(_document);
        var dialog = PanelWindow("Automation patterns", 610);
        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var control in controls) row.Children.Add(control);
            return row;
        }
        int[] counts = [1, 2, 4, 8, 16, 32, 64, 128];
        double here = MixDocument.PositionIn(clip, cursor) ?? clip.In;
        var origin = new ComboBox { Name = "PatternStart", Width = 160, ItemsSource = new[] { "Nearest beat", "First beat" }, SelectedIndex = 0 };
        var length = new ComboBox { Name = "PatternLength", Width = 116,
            ItemsSource = counts.Select(n => n < 4 ? n == 1 ? "1 beat" : "2 beats" : n == 4 ? "1 bar" : $"{n / 4} bars").ToArray() };
        var reverse = new CheckBox { Content = "Reverse", Name = "PatternReverse" };
        var presets = new ComboBox { Name = "PatternList", Width = 300 };
        var graph = new PatternGraph { Height = 74 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var range = Label("");
        var lane = new ComboBox { Name = "PatternSource", Width = 140, ItemsSource = Enum.GetNames<PatternLane>(),
            SelectedIndex = (int)(Timeline.Mode switch
            {
                EditMode.Bass => PatternLane.Bass, EditMode.Mid => PatternLane.Mid, EditMode.Treble => PatternLane.Treble,
                EditMode.Filter => PatternLane.Filter, EditMode.Tempo => PatternLane.Tempo, _ => PatternLane.Volume
            }) };
        var name = new TextBox { Name = "PatternName", PlaceholderText = "Name for saved curve", Width = 215, MaxLength = 48 };
        var copy = new Button { Content = "Copy" };
        var save = new Button { Content = "Save copy" };
        var delete = new Button { Content = "Delete saved" };
        var preview = new Button { Content = "Hear" };
        var paste = new Button { Content = "Paste", IsDefault = true };
        AutomationPattern[] choices = [];
        AutomationPattern? selected = null;
        BeatSpan? span = null;
        bool filling = false;
        int savedStart = 0;

        void Stop()
        {
            session.Stop();
            preview.Content = "Hear";
        }
        void Refresh()
        {
            if (filling || length.SelectedIndex < 0 || selected is null) return;
            Stop();
            bool backwards = reverse.IsChecked == true;
            graph.Display(selected, backwards);
            span = BeatSpan.From(clip, origin.SelectedIndex == 1 ? clip.In : here, counts[length.SelectedIndex]);
            range.Text = span is null ? "No complete selection" :
                $"{selected.Lane}   ·   {TimelineView.Clock(MixDocument.PlaceOf(clip, span.Start), true)} – {TimelineView.Clock(MixDocument.PlaceOf(clip, span.End), true)}   ·   {span.Count} beats";
            string? error = span is null ? "Choose fewer beats, start at the first beat or set the beat grid." : selected.Problem(clip, span);
            copy.IsEnabled = span is not null;
            preview.IsEnabled = paste.IsEnabled = error is null;
            delete.IsEnabled = presets.SelectedIndex >= savedStart;
            save.IsEnabled = _clipboard is not null;
            status.Text = error ?? (selected.Lane == PatternLane.Voices
                ? "The three curves apply to voices 1–3 on each SID. The residual stays unchanged."
                : "Change the length to stretch the pattern. Hear previews the edit in the mix.");
        }
        void Choose()
        {
            if (filling || presets.SelectedIndex < 0) return;
            selected = choices[presets.SelectedIndex];
            filling = true;
            length.SelectedIndex = Array.IndexOf(counts, selected.Beats);
            reverse.IsChecked = false;
            filling = false;
            Refresh();
        }
        void Reload(AutomationPattern? current)
        {
            filling = true;
            AutomationPattern[] leading = _clipboard is null ? [] : [_clipboard];
            savedStart = leading.Length + AutomationPattern.BuiltIns.Length;
            choices = [.. leading, .. AutomationPattern.BuiltIns, .. _settings.Patterns];
            presets.ItemsSource = choices.Select((p, i) => i >= savedStart ? $"Saved · {p.Name}" : p.Name).ToArray();
            presets.SelectedIndex = Math.Max(0, Array.IndexOf(choices, current));
            filling = false;
            Choose();
        }
        session.Status = text => { status.Text = text; if (!session.Active) preview.Content = "Hear"; };
        origin.SelectionChanged += (_, _) => Refresh();
        length.SelectionChanged += (_, _) => Refresh();
        reverse.IsCheckedChanged += (_, _) => Refresh();
        presets.SelectionChanged += (_, _) => Choose();
        copy.Click += (_, _) =>
        {
            if (span is null) return;
            var pattern = AutomationPattern.Capture(clip, (PatternLane)lane.SelectedIndex, span);
            if (pattern is null) { status.Text = "Cannot copy this curve. Try a shorter selection."; return; }
            Reload(_clipboard = pattern);
            status.Text = $"Copied {pattern.Lane} · {pattern.Beats} beats. Open another tune to paste, or name and save the copy.";
        };
        save.Click += (_, _) =>
        {
            if (_clipboard is null) return;
            string title = name.Text?.Trim() ?? "";
            if (title == "" || _settings.Patterns.Any(p => string.Equals(p.Name, title, StringComparison.OrdinalIgnoreCase)))
            { status.Text = "Enter a new name for the copied curve."; return; }
            if (_settings.Patterns.Count >= 128) { status.Text = "Delete a saved pattern first (128 maximum)."; return; }
            var saved = _clipboard with { Name = title };
            _settings.Patterns.Add(saved);
            _settings.Save();
            Reload(saved);
            name.Text = "";
            status.Text = "Saved for use in all projects.";
        };
        delete.Click += (_, _) =>
        {
            if (selected is null || presets.SelectedIndex < savedStart) return;
            _settings.Patterns.Remove(selected);
            _settings.Save();
            Reload(_clipboard);
        };
        preview.Click += (_, _) =>
        {
            if (session.Active) { Stop(); return; }
            if (span is null || selected is null) return;
            var draft = clip.Copy();
            selected.Paste(draft, span, reverse.IsChecked == true);
            var mix = new Mix { Gain = _document.Mix.Gain, Clips = [.. _document.Mix.Clips.Select(c => c == clip ? draft : c.Copy())] };
            session.Start(mix, MixDocument.PlaceOf(draft, span.Start), MixDocument.PlaceOf(draft, span.End));
            if (session.Active) preview.Content = "Stop";
        };
        paste.Click += (_, _) =>
        {
            if (span is null || selected is null || !_document.Mix.Clips.Contains(clip)) return;
            Stop();
            _document.Edit(() => selected.Paste(clip, span, reverse.IsChecked == true), $"Paste {selected.Name}");
            dialog.Close();
        };
        Reload(_clipboard);
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    new TextBlock { Text = clip.Title, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                    Row(Label("From"), origin, Label("Length"), length, reverse),
                    Row(Label("Pattern"), presets, delete), graph, range,
                    new Separator(),
                    Row(Label("Copy from this tune"), lane, copy),
                    Row(Label("Keep clipboard"), name, save),
                    status, DialogButtons(dialog, "Cancel", preview, paste)
                }
            }
        };
        await dialog.ShowDialog(this);
    }

    private sealed class PatternGraph : Control
    {
        private AutomationPattern? _pattern;
        private bool _reverse;
        public void Display(AutomationPattern pattern, bool reverse)
        {
            (_pattern, _reverse) = (pattern, reverse);
            InvalidateVisual();
        }
        public override void Render(DrawingContext context)
        {
            var area = new Rect(Bounds.Size);
            context.FillRectangle(Brushes.Black, area);
            if (_pattern is not { } pattern) return;
            var grid = new Pen(Brushes.DimGray, 0.6);
            for (int i = 1; i < 8; i++)
            {
                double x = area.Width * i / 8;
                context.DrawLine(grid, new Point(x, 0), new Point(x, area.Height));
            }
            double min = pattern.Lane == PatternLane.Filter ? -1 : pattern.Lane == PatternLane.Tempo ? 0.5 : 0;
            double max = Math.Max(1, pattern.Lines.Max(l => l.Max(p => p.Value)));
            Point Map(CurvePoint p) => new(2 + (_reverse ? 1 - p.At : p.At) * (area.Width - 4),
                5 + (max - p.Value) / (max - min) * (area.Height - 10));
            IBrush[] colours = [Brushes.Turquoise, Brushes.Gold, Brushes.HotPink];
            foreach (var (index, line) in pattern.Lines.Index())
            {
                var pen = new Pen(colours[index], 2);
                for (int i = 1; i < line.Length; i++)
                    context.DrawLine(pen, Map(line[i - 1]), Map(line[i]));
            }
        }
    }
}
