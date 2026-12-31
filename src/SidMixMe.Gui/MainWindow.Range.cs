using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void HookRanges() => Timeline.RangeRequested += EditMarkers;
    private void ShowRanges() => EditMarkers(_cursor);

    private void JumpMarker(int direction)
    {
        double end = _document.Player.Plan.Length;
        var marks = _document.Mix.Markers.Where(m => m.At <= end).OrderBy(m => m.At).ToArray();
        if (marks.Length == 0) { Say("Use Ctrl+Shift+M to add a marker."); return; }
        double slack = _document.Player.IsPlaying ? 0.6 : 0.001;
        var target = direction > 0
            ? marks.FirstOrDefault(m => m.At > _cursor + slack) ?? marks[0]
            : marks.LastOrDefault(m => m.At < _cursor - slack) ?? marks[^1];
        Seek(target.At);
        Say(target.Name);
    }

    private void LoopRange()
    {
        if (_document.Mix.Range == null) { Say("Select a passage on the ruler first."); return; }
        LoopSelection(_document.Mix.Range);
    }

    private void LoopSelection(MixRange selection)
    {
        if (selection.Within(_document.Player.Plan.Length) is not { } range || range.To - range.From < 0.05)
        {
            Say("Shift-drag the time ruler to select at least 50 ms.");
            return;
        }
        _cursor = range.From;
        ShowCursor();
        _document.Stems.Audition(null);
        _document.Stems.Prioritize(range.From, range.From, range.To);
        _document.Player.PlayLoop(range.From, range.To);
        Say($"Loop   {TimelineView.Clock(range.From, true)} – {TimelineView.Clock(range.To, true)}   ·   Space to stop");
    }

    private static string RangeTime(double seconds)
    {
        long ms = (long)Math.Round(seconds * 1000);
        return $"{ms / 60000}:{ms / 1000 % 60:00}.{ms % 1000:000}";
    }
    private static bool ReadTime(TextBox field, out double seconds)
    {
        seconds = 0;
        string[] parts = (field.Text ?? "").Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 2 || !double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out double tail) || !double.IsFinite(tail)) return false;
        if (parts.Length == 2)
        {
            if (tail >= 60 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int mins)) return false;
            seconds = mins * 60d;
        }
        seconds += tail;
        return seconds is >= 0 and <= int.MaxValue;
    }

    private async void EditMarkers(double at)
    {
        double length = _document.Player.Plan.Length;
        if (length <= 0) { Say("Add tunes to the timeline before setting markers."); return; }
        var dialog = PanelWindow("Markers & range", 610);
        static string Time(double seconds) => RangeTime(seconds);
        static bool Read(TextBox field, out double seconds) => ReadTime(field, out seconds);
        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        static StackPanel Row(params Control[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.AddRange(items);
            return row;
        }
        at = Math.Clamp(at, 0, length);
        var mix = _document.Mix;
        var markers = mix.Markers.OrderBy(m => m.At).ToList();
        var error = new TextBlock { Foreground = Brush.Parse(Colours.Bad), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        void Warn(string message) => (error.Text, error.IsVisible) = (message, true);
        var from = new TextBox { Name = "RangeFrom", Width = 104, Text = mix.Range is { } a ? Time(a.From) : "" };
        var to = new TextBox { Name = "RangeTo", Width = 104, Text = mix.Range is { } b ? Time(b.To) : "" };
        var clear = new Button { Content = "Clear range" };
        clear.Click += (_, _) => from.Text = to.Text = "";
        var rows = new ListBox { Name = "Markers", Height = Math.Clamp(ClientSize.Height - 430, 78, 133) };
        var title = new TextBox { Name = "MarkerName", Width = 200, MaxLength = 100, Text = $"Marker {markers.Count + 1}" };
        var position = new TextBox { Name = "MarkerAt", Width = 104, Text = Time(at) };
        var colour = new ComboBox
        {
            Name = "MarkerColour", Width = 110, ItemsSource = Colours.Tunes.Select(c => c.Name).ToArray(), SelectedIndex = markers.Count % Colours.Tunes.Length
        };
        var add = new Button { Content = "Add" };
        var clips = mix.Clips.OrderBy(c => c.Start).ToList();
        var anchor = new ComboBox
        {
            Name = "MarkerAnchor", Width = 370,
            ItemsSource = clips.Select((c, i) => $"{i + 1}.  {Time(c.Start)}  ·  {c.Title}").Prepend("Project time (fixed)").ToArray()
        };
        anchor.SelectedIndex = 0;
        ToolTip.SetTip(anchor, "A marker inside a tune follows the same note through moves, loops and tempo edits.");
        var change = new Button { Content = "Update" };
        var remove = new Button { Content = "Remove" };
        var useFrom = new Button { Content = "Set start" };
        var useTo = new Button { Content = "Set end" };
        var jump = new Button { Content = "Go to" };
        void Selected()
        {
            int i = rows.SelectedIndex;
            remove.IsEnabled = change.IsEnabled = jump.IsEnabled = i >= 0 && i < markers.Count;
            if (!remove.IsEnabled) return;
            var mark = markers[i];
            title.Text = mark.Name;
            position.Text = Time(mark.At);
            colour.SelectedIndex = mark.Colour;
            anchor.SelectedIndex = clips.FindIndex(c => c.Id == mark.Anchor?.ClipId) + 1;
        }
        void Reload(int selection)
        {
            rows.ItemsSource = markers.Select(m => Row(
                new Border { Background = Colours.Tunes[m.Colour].Wave, Width = 10, Height = 14 },
                Label(Time(m.At)), new TextBlock { Width = 390,
                    Text = m.Anchor is null ? m.Name : $"{m.Name}  ·  follows #{clips.FindIndex(c => c.Id == m.Anchor.ClipId) + 1}",
                    TextTrimming = TextTrimming.CharacterEllipsis })).ToArray();
            rows.SelectedIndex = selection;
            if (selection >= 0) rows.ScrollIntoView(selection);
            Selected();
            error.IsVisible = false;
        }
        void Store(bool replace)
        {
            string name = title.Text?.Trim() ?? "";
            if (name.Length == 0 || name.Any(char.IsControl)) { Warn("Give the marker a name."); return; }
            if (!Read(position, out double when) || when > length + 0.00051) { Warn("Choose a position within the mix."); return; }
            var marker = new MixMarker(Math.Min(when, length), name, Math.Max(0, colour.SelectedIndex));
            int index = replace ? rows.SelectedIndex : -1;
            if (anchor.SelectedIndex > 0)
            {
                var clip = clips[anchor.SelectedIndex - 1];
                var time = new TimeMap(clip.Speed, clip.Tempo);
                double end = clip.Start + time.ToHeard(clip.Out) - time.ToHeard(clip.In);
                if (when < clip.Start - 0.00051 || when > end + 0.00051)
                { Warn($"Choose a position inside this tune ({Time(clip.Start)} – {Time(end)})."); return; }
                var link = index >= 0 && Time(markers[index].At) == Time(when) && markers[index].Anchor?.ClipId == clip.Id
                    ? markers[index].Anchor
                    : MarkerAnchor.At(clip, Math.Clamp(time.ToArranged(when - clip.Start + time.ToHeard(clip.In)), clip.In, clip.Out));
                marker = marker with { Anchor = link };
            }
            if (markers.Where((_, i) => i != index).Any(m => Time(m.At) == Time(marker.At)))
            { Warn("A marker already exists here. Select it and choose Update."); return; }
            if (index >= 0) markers.RemoveAt(index);
            markers.Add(marker);
            markers.Sort((x, y) => x.At.CompareTo(y.At));
            Reload(markers.IndexOf(marker));
        }
        rows.SelectionChanged += (_, _) => Selected();
        Reload(markers.FindIndex(m => Math.Abs(m.At - at) * Timeline.Scale <= 4));
        add.Click += (_, _) => Store(false);
        change.Click += (_, _) => Store(true);
        remove.Click += (_, _) =>
        {
            if (rows.SelectedIndex >= 0) markers.RemoveAt(rows.SelectedIndex);
            Reload(-1);
        };
        useFrom.Click += (_, _) => from.Text = position.Text;
        useTo.Click += (_, _) => to.Text = position.Text;
        jump.Click += (_, _) => { if (rows.SelectedIndex >= 0) Seek(Math.Min(markers[rows.SelectedIndex].At, length)); };
        var apply = new Button { Content = "Apply", Classes = { "accent" } };
        var loop = new Button { Content = "Apply & loop" };
        void Save(bool listen)
        {
            MixRange? selected = null;
            if (!string.IsNullOrWhiteSpace(from.Text) || !string.IsNullOrWhiteSpace(to.Text))
            {
                if (mix.Range is { } old && from.Text == Time(old.From) && to.Text == Time(old.To)) selected = old;
                else if (Read(from, out double left) && Read(to, out double right) && right <= length + 0.00051 && left < Math.Min(right, length))
                    selected = new(left, Math.Min(right, length));
                else { Warn("Choose a start and a later end inside the mix, or clear both fields."); return; }
            }
            if (listen && (selected?.Within(length) is not { } span || span.To - span.From < 0.05))
            { Warn("Select at least 50 ms to loop."); return; }
            if (_document.Mix == mix && (mix.Range != selected || !markers.SequenceEqual(mix.Markers)))
                _document.Edit(() => (mix.Range, mix.Markers) = (selected, markers));
            dialog.Close();
            if (listen) LoopRange();
        }
        apply.Click += (_, _) => Save(false);
        loop.Click += (_, _) => Save(true);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8, Children =
            {
                Label("Shift-drag the ruler or enter minutes:seconds. Export can use this range."),
                Row(Label("Start"), from, Label("End"), to, clear),
                rows, Row(Label("At"), position, title, colour, add),
                Row(Label("Follow"), anchor),
                Row(change, remove, jump, useFrom, useTo),
                new TextBlock { Text = "Add or update a marker, then apply. Ctrl+, and Ctrl+. jump between markers.", TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft), FontSize = 12 },
                error, DialogButtons(dialog, "Cancel", loop, apply)
            }
        };
        await dialog.ShowDialog(this);
    }
}
