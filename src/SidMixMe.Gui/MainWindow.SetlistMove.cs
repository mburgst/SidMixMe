using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private SetlistPlacement? _moving;
    private int _boundary = -1;
    private string? _beforeMove;
    private string? _moveMessage;

    private SetlistPlacement? Positions(string[] ids)
    {
        var list = _document.Mix.Setlist;
        var chosen = ids.ToHashSet();
        if (chosen.Count == 0 || chosen.Count >= list.Count || list.Count(c => chosen.Contains(c.Id)) != chosen.Count) return null;
        return new(list, chosen, _document.Options, _estimate.Seconds,
            _links.Entries.Where(p => p.Value.Locked).Select(p => p.Key).ToHashSet());
    }

    private static IBrush PositionColour(int fit) => RatingColours[fit >= 75 ? 4 : fit >= 45 ? 3 : 2];

    private static string MoveTime(double seconds, double baseline) =>
        $"≈{TimelineView.Clock(seconds, true)} ({seconds - baseline:+0.0;-0.0;0}s)";

    private void HidePositions()
    {
        if (_boundary < 0) return;
        _boundary = -1;
        MoveMarks.Children.Clear();
        if (StatusText.Text == _moveMessage) Say(_beforeMove ?? "");
        _beforeMove = _moveMessage = null;
    }

    // The overlay never takes pointer input or replaces a list row. Native
    // drag/drop keeps working when a background analysis refreshes the list.
    internal void ShowPositions(SetlistPlacement positions, int boundary)
    {
        if (_boundary == boundary) return;
        if (_boundary < 0) _beforeMove = StatusText.Text;
        _boundary = boundary;
        var slot = positions.Slots[positions.AtBoundary(boundary)];
        string best = positions.Best < 0 ? "" : $"  ·  Best #{positions.Best + 1}";
        _moveMessage = $"Move to #{slot.Index + 1}  ·  In {slot.Entry?.ToString() ?? "—"}  /  Out {slot.Exit?.ToString() ?? "—"}  ·  " +
            MoveTime(slot.Seconds, positions.Baseline) + best + "  ·  Shift-drop to hear";
        Say(_moveMessage);
        MoveMarks.Children.Clear();
        void Line(int before, double y)
        {
            var option = positions.Slots[positions.AtBoundary(before)];
            bool active = before == boundary;
            var mark = new Border
            {
                Background = PositionColour(option.Fit), Height = active ? 3 : 2,
                Width = active ? Math.Max(1, SetlistBox.Bounds.Width - 10) : option.Index == positions.Best ? 36 : 14
            };
            Canvas.SetTop(mark, Math.Clamp(y - 1, 0, Math.Max(0, SetlistBox.Bounds.Height - mark.Height)));
            MoveMarks.Children.Add(mark);
        }
        foreach (var row in SetlistBox.GetRealizedContainers())
        {
            int i = SetlistBox.IndexFromContainer(row);
            if (i < 0 || row.TranslatePoint(default, SetlistBox) is not { } p) continue;
            if (p.Y >= -1 && p.Y < SetlistBox.Bounds.Height) Line(i, p.Y);
            if (i == SetlistBox.ItemCount - 1 && p.Y + row.Bounds.Height <= SetlistBox.Bounds.Height + 1)
                Line(i + 1, p.Y + row.Bounds.Height);
        }
    }

    internal async void PreviewMove(string[] ids, int? boundary = null)
    {
        var source = _document.Mix;
        long revision = _document.Revision;
        if (Positions(ids) is not { } positions) { Say("Choose part of the setlist to move."); return; }
        var dialog = PanelWindow("Preview move", 692);
        using var session = new DraftLoop(_document);
        var list = new ListBox { Name = "MoveSlots", Height = 156 };
        var best = new Button { Content = "Best position", IsEnabled = positions.Best >= 0 };
        var enter = new Button { Content = "Hear entry", IsEnabled = false };
        var leave = new Button { Content = "Hear exit", IsEnabled = false };
        var stop = new Button { Content = "Stop" };
        var move = new Button { Content = "Move", IsEnabled = false, Classes = { "accent" } };
        static TextBlock Text(string text, string colour = Colours.Text) => new()
        {
            Text = text, Foreground = Brush.Parse(colour), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MinHeight = 18
        };
        var totals = Text("", Colours.Accent);
        totals.Name = "MoveTotals";
        var entry = Text("");
        var exit = Text("");
        var status = Text("", Colours.Soft);
        session.Status = s => status.Text = s;
        SetlistPlacement.Trial? ready = null;
        CancellationTokenSource? active = null;
        static string Scores(int? a, int? b) => $"In {a?.ToString() ?? "—"}   /   Out {b?.ToString() ?? "—"}";
        list.ItemTemplate = new FuncDataTemplate<SetlistPlacement.Slot>((slot, _) =>
        {
            if (slot == null) return new Border();
            var marker = slot.Current ? "Current" : slot.Index == positions.Best ? "Best" : !slot.Eligible ? "Manual" : "";
            var rating = Text(Scores(slot.Entry, slot.Exit));
            rating.Foreground = PositionColour(slot.Fit);
            var pair = Text($"{positions.Before(slot.Index)?.Title ?? "Start"}  →  {positions.After(slot.Index)?.Title ?? "End"}");
            ToolTip.SetTip(pair, pair.Text);
            var hint = Text(marker, slot.Index == positions.Best ? Colours.Accent : Colours.Soft);
            var row = new Grid { ColumnDefinitions = new("40,*,148,76"), ColumnSpacing = 6 };
            row.Children.Add(Text($"#{slot.Index + 1}"));
            Grid.SetColumn(pair, 1); row.Children.Add(pair);
            Grid.SetColumn(rating, 2); row.Children.Add(rating);
            Grid.SetColumn(hint, 3); row.Children.Add(hint);
            return row;
        });
        list.ItemsSource = positions.Slots;
        bool Valid() => _document.Mix == source && _document.Revision == revision && !_document.IsEditing;
        static void Side(TextBlock label, string title, Clip? a, Clip? b, TransitionRating? result)
        {
            label.Text = result == null ? title + "   ·   No neighbour" : $"{title}   ·   {result.Score}/100   ·   {a?.Title}  →  {b?.Title}   ·   {result.Reason}";
            label.Foreground = result == null ? RatingColours[1] : PositionColour(result.Score);
            ToolTip.SetTip(label, label.Text);
        }
        async void Select()
        {
            active?.Cancel();
            session.Stop();
            ready = null;
            move.IsEnabled = enter.IsEnabled = leave.IsEnabled = false;
            if (list.SelectedItem is not SetlistPlacement.Slot slot) return;
            entry.Text = exit.Text = "";
            status.Text = slot.Eligible ? "Move updates only the setlist." : "Manual move · a pinned or protected row changes position. The timeline stays as it is.";
            totals.Text = $"Planning #{slot.Index + 1}   ·   {MoveTime(slot.Seconds, positions.Baseline)}";
            using var work = active = new CancellationTokenSource();
            var token = work.Token;
            try
            {
                await Task.Delay(100, token);
                var trial = await Task.Run(() => positions.Preview(slot.Index, token), token);
                if (token.IsCancellationRequested) return;
                if (!Valid()) { status.Text = "Project changed. Reopen this preview."; return; }
                ready = trial;
                totals.Text = $"Automatic mix   ·   {TimelineView.Clock(positions.Baseline, true)} → {MoveTime(trial.Seconds, positions.Baseline)}";
                Side(entry, "Entry", positions.Before(slot.Index), positions.First, trial.In);
                Side(exit, "Exit", positions.Last, positions.After(slot.Index), trial.Out);
                enter.IsEnabled = trial.Entry != null;
                leave.IsEnabled = trial.Exit != null;
                move.IsEnabled = !slot.Current;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = ex.GetBaseException().Message; }
            finally { if (active == work) active = null; }
        }
        void Hear(Clip? c)
        {
            if (ready == null || c == null || !Valid()) return;
            var (from, to) = PreviewRange(c);
            if (to - from > 0.05) session.Start(ready.Mix, from, to);
        }
        list.SelectionChanged += (_, _) => Select();
        enter.Click += (_, _) => Hear(ready?.Entry);
        leave.Click += (_, _) => Hear(ready?.Exit);
        stop.Click += (_, _) => session.Stop();
        best.Click += (_, _) => { list.SelectedIndex = positions.Best; list.ScrollIntoView(list.SelectedIndex); };
        move.Click += (_, _) =>
        {
            if (!Valid() || ready == null || list.SelectedIndex < 0) return;
            session.Stop();
            DropBlock(ids, positions.Boundary(list.SelectedIndex));
            dialog.Close();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 7, Children =
            {
                Text(positions.Count == 1 ? positions.First.Title : $"{positions.Count} tunes   ·   {positions.First.Title} … {positions.Last.Title}"),
                Text("Choose a gap. Quick ratings use tempo, key and level. The selected position uses the full plan.", Colours.Soft),
                list, totals, entry, exit,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { best, enter, leave, stop } },
                status, DialogButtons(dialog, "Cancel", move)
            }
        };
        int initial = boundary.HasValue ? positions.AtBoundary(boundary.Value) : Math.Max(0, positions.Best);
        dialog.Opened += (_, _) => { list.SelectedIndex = initial; list.ScrollIntoView(initial); };
        try { await dialog.ShowDialog(this); }
        finally { active?.Cancel(); }
    }
}
