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

    private async void ShowPatternEditor(Clip clip, double cursor, AutomationPattern? preset = null)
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
        var graph = new PatternGraph { Height = 65 };
        var strength = new Slider { Name = "PatternAmount", Value = 100, Maximum = 100, Width = 128 };
        var amount = Label("100%");
        amount.Width = 48;
        var chip = new ComboBox { Name = "PatternChip", Width = 112, SelectedIndex = 0,
            ItemsSource = new[] { "All chips" }.Concat(Enumerable.Range(1, clip.Tracks.Count / 4).Select(n => $"SID {n}")).ToArray() };
        var voice = new ComboBox { Name = "PatternVoice", Width = 134,
            ItemsSource = new[] { "Auto voices", "Voice 1", "Voice 2", "Voice 3" }, SelectedIndex = 0 };
        chip.SelectedIndex = 0;
        var takes = new ComboBox { Name = "PatternEdits", Width = 318 };
        var toggle = new Button { Content = "Bypass", Name = "PatternToggle" };
        var applied = Row(Label("Applied"), takes, toggle);
        applied.IsVisible = clip.PatternTakes is { Length: > 0 };
        PatternRoute Route() => new(Math.Max(0, chip.SelectedIndex), Math.Max(0, voice.SelectedIndex), (int)Math.Round(strength.Value));
        var previous = _document.Previous(clip);
        BeatSpan? outgoing = null;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var range = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var lane = new ComboBox { Name = "PatternSource", Width = 150, ItemsSource = Enum.GetNames<PatternLane>().Append("All curves").ToArray(),
            SelectedIndex = (int)(Timeline.Mode switch
            {
                EditMode.Bass => PatternLane.Bass, EditMode.Mid => PatternLane.Mid, EditMode.Treble => PatternLane.Treble,
                EditMode.Filter => PatternLane.Filter, EditMode.Tempo => PatternLane.Tempo, _ => PatternLane.Volume
            }) };
        var name = new TextBox { Name = "PatternName", PlaceholderText = "Name for saved curve", Width = 215, MaxLength = 48 };
        var copy = new Button { Content = "Copy" };
        var save = new Button { Content = "Save copy" };
        var delete = new Button { Content = "Delete saved" };
        var compare = new PreviewSwitch(session);
        var current = new Button { Content = "A · Original" };
        var preview = new Button { Content = "B · Pattern" };
        var stop = new Button { Content = "Stop" };
        var paste = new Button { Content = "Paste", IsDefault = true };
        AutomationPattern[] choices = [];
        AutomationPattern? selected = null;
        BeatSpan? span = null;
        bool filling = false;
        int savedStart = 0;

        void Stop() => session.Stop();
        void Refresh()
        {
            if (filling || length.SelectedIndex < 0 || selected is null) return;
            Stop();
            bool backwards = reverse.IsChecked == true;
            amount.Text = $"{Route().Strength}%";
            bool voices = selected.Parts.Any(p => p.Lane == PatternLane.Voices);
            voice.IsEnabled = voices;
            span = BeatSpan.From(clip, origin.SelectedIndex == 1 ? clip.In : here, counts[length.SelectedIndex]);
            range.Text = span is null ? "No complete selection" :
                $"{string.Join(" + ", selected.Parts.Select(p => p.Lane))}   ·   {TimelineView.Clock(MixDocument.PlaceOf(clip, span.Start), true)} – {TimelineView.Clock(MixDocument.PlaceOf(clip, span.End), true)}   ·   {span.Count} beats";
            string? error = span is null ? "Choose fewer beats, start at the first beat or set the beat grid." : selected.Problem(clip, span);
            outgoing = selected.Effect == PatternEffect.Exchange && previous is not null ? span?.MapTo(clip, previous) : null;
            if (selected.Effect == PatternEffect.Exchange && (outgoing is null || previous is null ||
                previous.Tracks.Count < Math.Max(1, Route().Chip) * 4))
                error = "Choose the incoming tune and fewer beats. Both voices must overlap for the full selection.";
            if (Route().Strength == 0) error = "Increase the amount above 0% to paste.";
            graph.Display(selected, backwards, Route(), clip, error is null ? span : null, previous, outgoing);
            copy.IsEnabled = span is not null;
            current.IsEnabled = preview.IsEnabled = paste.IsEnabled = error is null;
            delete.IsEnabled = presets.SelectedIndex >= savedStart;
            save.IsEnabled = _clipboard is not null;
            status.Text = error ?? (selected.Effect switch
            {
                PatternEffect.DrumLoop => "Repeat the drum voice and lower the other two. Amount controls the level change.",
                PatternEffect.EchoBreak => "Repeat the first quarter on the melody voice with falling gain. Amount controls the decay.",
                PatternEffect.MelodyOnly => "Keep the melody and fade the other two voices. Choose a voice to override detection.",
                PatternEffect.Exchange => $"Hand the melody from {previous?.Title} to this tune. Both curves are one edit.",
                _ => voices ? "Route the voice curves to all oscillators or just one. The residual stays unchanged."
                    : "Amount blends the pattern into the existing curve. B previews the edit in the mix."
            });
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
            savedStart = leading.Length + AutomationPattern.BuiltIns.Length + AutomationPattern.More.Length;
            choices = [.. leading, .. AutomationPattern.BuiltIns, .. AutomationPattern.More, .. _settings.Patterns];
            presets.ItemsSource = choices.Select((p, i) => i >= savedStart ? $"Saved · {p.Name}" : p.Name).ToArray();
            presets.SelectedIndex = Math.Max(0, Array.IndexOf(choices, current));
            filling = false;
            Choose();
        }
        session.Status = text => status.Text = text;
        origin.SelectionChanged += (_, _) => Refresh();
        length.SelectionChanged += (_, _) => Refresh();
        reverse.IsCheckedChanged += (_, _) => Refresh();
        chip.SelectionChanged += (_, _) => Refresh();
        voice.SelectionChanged += (_, _) => Refresh();
        strength.ValueChanged += (_, _) => Refresh();
        takes.SelectionChanged += (_, _) =>
        {
            if (takes.SelectedIndex >= 0) toggle.Content = clip.PatternTakes![takes.SelectedIndex].Enabled ? "Bypass" : "Enable";
        };
        if (clip.PatternTakes is { Length: > 0 } edits)
        {
            takes.ItemsSource = edits.Select(t => $"{(t.Enabled ? "On" : "Off")} · {t.Name} · {TimelineView.Clock(t.From, true)}").ToArray();
            takes.SelectedIndex = edits.Length - 1;
        }
        toggle.Click += (_, _) =>
        {
            if (takes.SelectedIndex < 0 || clip.PatternTakes is not { } layers) return;
            Stop();
            var take = layers[takes.SelectedIndex];
            bool changed = false;
            _document.Edit(() => changed = take.Toggle(clip), $"Toggle {take.Name}");
            if (changed) dialog.Close();
            else status.Text = "Later edits or tempo protection affect this selection. Your changes have been kept.";
        };
        presets.SelectionChanged += (_, _) => Choose();
        copy.Click += (_, _) =>
        {
            if (span is null) return;
            var pattern = lane.SelectedIndex == Enum.GetValues<PatternLane>().Length
                ? AutomationPattern.CaptureAll(clip, span, Route().Chip)
                : AutomationPattern.Capture(clip, (PatternLane)lane.SelectedIndex, span, Route().Chip);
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
        void Hear(bool useB)
        {
            if (span is null || selected is null) return;
            var draft = clip.Copy();
            selected.Apply(draft, span, reverse.IsChecked == true, Route(), false);
            var mix = new Mix { Gain = _document.Mix.Gain, Clips = [.. _document.Mix.Clips.Select(c => c == clip ? draft : c.Copy())] };
            if (outgoing is not null && previous is not null)
                selected.Apply(mix.Clips.First(c => c.Id == previous.Id), outgoing, reverse.IsChecked == true, Route(), false, true);
            PreviewSwitch.Region Region(Mix project, Clip anchor) =>
                new(project, MixDocument.PlaceOf(anchor, span.Start), MixDocument.PlaceOf(anchor, span.End), anchor);
            compare.Play(useB, Region(_document.Mix, clip), Region(mix, draft));
        }
        current.Click += (_, _) => Hear(false);
        preview.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => Stop();
        paste.Click += (_, _) =>
        {
            if (span is null || selected is null || !_document.Mix.Clips.Contains(clip)) return;
            Stop();
            _document.Edit(() =>
            {
                selected.Apply(clip, span, reverse.IsChecked == true, Route());
                if (outgoing is not null && previous is not null)
                    selected.Apply(previous, outgoing, reverse.IsChecked == true, Route(), leaving: true);
            }, $"Paste {selected.Name}");
            dialog.Close();
        };
        Reload(preset ?? _clipboard);
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(14), Spacing = 5,
                Children =
                {
                    new TextBlock { Text = clip.Title, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                    Row(Label("From"), origin, Label("Length"), length, reverse),
                    Row(Label("Pattern"), presets, delete), graph, range,
                    Row(Label("Amount"), strength, amount, chip, voice),
                    applied,
                    Row(current, preview, stop, compare.Controls),
                    Row(Label("Copy from this tune"), lane, copy),
                    Row(Label("Keep clipboard"), name, save),
                    status, DialogButtons(dialog, "Cancel", paste)
                }
            }
        };
        await dialog.ShowDialog(this);
    }

    private sealed class PatternGraph : Control
    {
        private readonly List<(string Label, CurvePoint[] Points)> _lines = [];
        private static readonly IBrush[] Colours = [Brushes.Turquoise, Brushes.Gold, Brushes.HotPink, Brushes.LimeGreen,
            Brushes.Orchid, Brushes.Orange, Brushes.CornflowerBlue, Brushes.White, Brushes.Coral];

        public void Display(AutomationPattern pattern, bool reverse, PatternRoute route, Clip clip,
            BeatSpan? span, Clip? previous, BeatSpan? outgoing)
        {
            _lines.Clear();
            if (span is not null)
            {
                Add(clip, span, false);
                if (previous != null && outgoing != null) Add(previous, outgoing, true);
            }
            else
            {
                foreach (var part in pattern.Parts)
                    foreach (var line in part.Lines)
                        _lines.Add((part.Lane.ToString(), reverse ? [.. line.Select(p => p with { At = 1 - p.At })] : line));
            }
            ToolTip.SetTip(this, string.Join("  ·  ", _lines.Select(l => l.Label)));
            InvalidateVisual();

            void Add(Clip original, BeatSpan region, bool leaving)
            {
                var draft = original.Copy();
                pattern.Apply(draft, region, reverse, route, leaving: leaving);
                foreach (var edit in draft.PatternTakes![^1].Changes)
                {
                    var curve = edit.CurveOf(draft);
                    double neutral = edit.Lane == PatternLane.Filter ? 0 : 1;
                    string label = edit.Track < 0 ? edit.Lane.ToString() :
                        $"SID {edit.Track / 4 + 1} V{edit.Track % 4 + 1}" + (edit.Now is null ? "" : " loop");
                    if (leaving) label = $"Outgoing {label}";
                    _lines.Add((label, [new(0, curve.At(region.Start, neutral)),
                        .. edit.After.Where(p => p.At > region.Start && p.At < region.End)
                            .Select(p => p with { At = region.Fraction(p.At) }),
                        new(1, curve.At(region.End, neutral))]));
                }
            }
        }

        public override void Render(DrawingContext context)
        {
            var area = new Rect(Bounds.Size);
            context.FillRectangle(Brushes.Black, area);
            if (_lines.Count == 0) return;
            var grid = new Pen(Brushes.DimGray, 0.6);
            for (int i = 1; i < 8; i++)
            {
                double x = area.Width * i / 8;
                context.DrawLine(grid, new Point(x, 0), new Point(x, area.Height));
            }
            double min = Math.Min(0, _lines.Min(l => l.Points.Min(q => q.Value)));
            double max = Math.Max(1, _lines.Max(l => l.Points.Max(q => q.Value)));
            Point Map(CurvePoint p) => new(2 + p.At * (area.Width - 4),
                5 + (max - p.Value) / (max - min) * (area.Height - 10));
            foreach (var (index, (_, line)) in _lines.Index())
            {
                var pen = new Pen(Colours[index % Colours.Length], 2);
                for (int i = 1; i < line.Length; i++)
                    context.DrawLine(pen, Map(line[i - 1]), Map(line[i]));
            }
        }
    }
}
