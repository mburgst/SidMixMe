using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    // All auditions here are private snapshots. Evaluating a manual take must
    // never run the planner, shuffle the three drafts or alter the undo stack.
    private async Task ShowDjEvents(Window owner, DjAlternative take, bool evaluate, Action<string> rated)
    {
        var dialog = PanelWindow("DJ events and ratings", 702);
        using var session = new DraftLoop(_document);
        using var pending = new CancellationTokenSource();
        var token = pending.Token;
        var list = new ListBox { Name = "DjEvents", Height = 112 };
        var ruler = new DjEventRuler { Height = 36, Name = "DjEventRuler" };
        var play = new Button { Content = "Hear event", Name = "DjHearEvent" };
        var solo = new Button { Content = "Isolate voices", Name = "DjIsolate" };
        var stop = new Button { Content = "Stop" };
        var score = new Button { Content = "Re-evaluate", Name = "DjScore" };
        var status = new TextBlock { Foreground = Brush.Parse(Colours.Soft), TextTrimming = TextTrimming.CharacterEllipsis };
        var measured = new TextBlock { Name = "DjMeasurement", TextWrapping = TextWrapping.Wrap, MinHeight = 34,
            Text = "Compare the generated take with this edit. Preview mutes are excluded." };
        var grades = new StackPanel { Name = "DjGrades", Spacing = 3 };
        var bars = new CheckBox { Content = "Bar ratings", Name = "DjBars" };
        var conflicts = new CheckBox { Content = "Conflicts only", Name = "DjConflicts" };
        var prev = new Button { Content = "‹ Previous", Name = "DjPrevConflict" };
        var next = new Button { Content = "Next conflict ›", Name = "DjNextConflict" };
        ToolTip.SetTip(prev, "Previous conflict (Shift+F3)");
        ToolTip.SetTip(next, "Next conflict (F3)");
        var move = Row(conflicts, prev, next);
        var title = new TextBlock { Text = $"{take.Choice.Style}   ·   {take.Beats / 4} bars   ·   Click a marker to listen",
            FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var a = new Button { Content = "A · Before", Name = "DjBarBefore" };
        var b = new Button { Content = "B · Softer", Name = "DjBarAfter" };
        var keep = new Button { Content = "Keep bar", Name = "DjBarKeep", Classes = { "accent" } };
        var discard = new Button { Content = "Discard", Name = "DjBarDiscard" };
        var ab = Row(a, b, keep, discard);
        ab.IsVisible = false;
        Action? restore = null;
        Mix? before = null;
        var soften = new Button { Content = "Soften clash", Name = "DjSoften", IsEnabled = false };
        var undo = new Button { Content = "Undo bar", Name = "DjUndoBar", IsEnabled = false };
        ToolTip.SetTip(soften, "Reduce a competing outgoing melody only in this bar. Kept parts stay untouched. Apply in the editor to save.");
        var edits = new Stack<(int Bar, Action Revert)>();
        DjMoment[] moments = [];
        DjBar[] ratings = [];
        int[] visible = [];
        int Selection() => (uint)list.SelectedIndex < visible.Length ? visible[list.SelectedIndex] : -1;
        void Enable()
        {
            bool editing = restore != null;
            int index = Selection();
            soften.IsEnabled = !editing && score.IsEnabled && index >= 0 && take.CanSoften(ratings[index]);
            undo.IsEnabled = !editing && score.IsEnabled && edits.Count > 0;
            next.IsEnabled = prev.IsEnabled = visible.Any(i => i != index && ratings[i].Conflict);
            list.IsEnabled = ruler.IsEnabled = bars.IsEnabled = move.IsEnabled = !editing;
            ab.IsVisible = editing;
        }
        double When(DjMoment e) => MixDocument.PlaceOf(take.Left, take.Exit.From + e.Fraction * (take.Exit.To - take.Exit.From));
        var review = ReviewRange(new TransitionInfo(take.Left, take.Right, TransitionKind.Manual, null), 2, 2);
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var item in controls) row.Children.Add(item);
            return row;
        }
        static StackPanel Numbers(string label, DjGrades? g)
        {
            var cells = new[] { "Rhythm", "Bass", "Harmony", "Level", "Voices", "Overall" };
            if (g != null) cells = [.. new[] { g.Rhythm, g.Bass, g.Harmony, g.Level, g.Voices, g.Overall }.Select(x => x.ToString())];
            var row = Row(new TextBlock { Text = label, Width = 104 });
            foreach (var n in cells) row.Children.Add(new TextBlock { Text = n, Width = 82,
                TextAlignment = TextAlignment.Center, Foreground = Brush.Parse(label == "Draft" ? Colours.Accent : Colours.Soft) });
            return row;
        }
        grades.Children.Add(Numbers("Fit / 100", null));
        void Rate()
        {
            var (original, edited) = take.Evaluate();
            grades.Children.Clear();
            grades.Children.Add(Numbers("Fit / 100", null));
            grades.Children.Add(Numbers("Generated", original));
            grades.Children.Add(Numbers("Draft", edited));
            rated($"Pattern fit {original.Overall} → {edited.Overall}/100");
        }
        async Task ListenAndRate()
        {
            score.IsEnabled = false;
            Enable();
            try
            {
                Rate();
                measured.Text = "Checking the generated and edited stereo signals…";
                var result = await take.EvaluateAudio(_document.Stems, token);
                if (token.IsCancellationRequested) return;
                measured.Text = result is { } pair
                    ? $"Stereo penalty {pair.Generated:0.00} → {pair.Draft:0.00}  ·  Lower is better. Preview mutes are excluded."
                    : "Beat estimates only. Audio is unavailable. Use Retry audio in the editor.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) measured.Text = ex.GetBaseException().Message; }
            finally { if (!token.IsCancellationRequested) { score.IsEnabled = true; Enable(); } }
        }
        void Hear(bool isolated, Mix? original = null)
        {
            if ((uint)list.SelectedIndex >= moments.Length) return;
            var moment = moments[list.SelectedIndex];
            double t = When(moment);
            double from = Math.Max(review.From, t - 1.5), to = Math.Min(review.To, t + 2.5);
            if (bars.IsChecked == true)
            {
                double end = When(moment with { Fraction = (Selection() + 1.0) / ratings.Length });
                (from, to) = (Math.Max(review.From, t - 0.4), Math.Min(review.To, end + 0.4));
            }
            session.Compare(original ?? (isolated ? take.Isolated(moment) : take.Mix), from, to, take.Right, false);
            status.Text = (restore != null ? original != null ? "A · Before" : "B · Softer" :
                isolated ? $"Isolated {moment.Voices}" : "Full mix") + $"   ·   {TimelineView.Clock(t, true)}";
        }
        session.Status = text => { if (!session.Active) status.Text = text; };
        void Fill(int selected = -1)
        {
            bool playing = session.Active;
            list.SelectedIndex = -1;
            bool byBar = bars.IsChecked == true;
            title.IsVisible = !byBar;
            move.IsVisible = byBar;
            ratings = byBar ? take.Bars() : [];
            visible = [.. Enumerable.Range(0, ratings.Length).Where(i => conflicts.IsChecked != true || ratings[i].Conflict)];
            moments = byBar ? [.. visible.Select(i => new DjMoment((double)i / ratings.Length,
                ratings[i].Label, ratings[i].Outgoing, ratings[i].Incoming))] : take.Events();
            ruler.Items = moments;
            ruler.Ratings = ratings;
            list.ItemsSource = moments.Select(e =>
            {
                int beat = (int)Math.Floor(e.Fraction * take.Beats + 1e-6);
                if (byBar) return $"{TimelineView.Clock(When(e), true)}    ·    {e.What}";
                return $"{TimelineView.Clock(When(e), true)}    ·    Bar {1 + beat / 4}, beat {1 + beat % 4}    ·    {e.What}    {e.Voices}";
            }).ToArray();
            play.Content = byBar ? "Hear bar" : "Hear event";
            play.IsEnabled = moments.Length > 0;
            solo.IsEnabled = false;
            status.Text = byBar ? "F3 jumps to a conflict. Shift+F3 goes back." : "";
            if (moments.Length > 0)
            {
                int row = Array.IndexOf(visible, selected);
                if (row < 0 && selected >= 0) row = Array.FindIndex(visible, i => i > selected);
                list.SelectedIndex = row >= 0 ? row : byBar ? Array.IndexOf(visible, visible.MinBy(i => ratings[i].Score)) : 0;
                list.ScrollIntoView(list.SelectedIndex);
            }
            else
            {
                if (playing) session.Stop();
                status.Text = ratings.Length > 0 ? "No conflicts. Clear the filter to see every bar." : "No ratings available.";
            }
            Enable();
            ruler.InvalidateVisual();
        }
        ruler.Bars = take.Beats / 4;
        ruler.Choose = index =>
        {
            int row = bars.IsChecked == true ? Array.IndexOf(visible, index) : index;
            if (row < 0) return;
            list.SelectedIndex = row;
            list.ScrollIntoView(row);
            Hear(false);
        };
        list.SelectionChanged += (_, _) =>
        {
            ruler.Selected = list.SelectedIndex;
            ruler.InvalidateVisual();
            Enable();
            if ((uint)list.SelectedIndex >= moments.Length) return;
            var m = moments[list.SelectedIndex];
            solo.IsEnabled = m.Incoming > 0 || m.Outgoing > 0;
            if (bars.IsChecked == true)
            {
                var bar = ratings[Selection()];
                status.Text = $"Activity change {bar.Change:+0%;-0%;0%}   ·   {bar.Reason}" +
                    (bar.Outgoing > 0 && !take.CanSoften(bar) ? "   ·   Kept part" : "");
            }
            if (session.Active) Hear(false);
        };
        Fill();
        bars.IsCheckedChanged += (_, _) => Fill();
        conflicts.IsCheckedChanged += (_, _) => Fill(Selection());
        void Jump(int direction)
        {
            for (int step = 1; step <= visible.Length; step++)
            {
                int row = (list.SelectedIndex + visible.Length + direction * step) % visible.Length;
                if (!ratings[visible[row]].Conflict) continue;
                list.SelectedIndex = row;
                list.ScrollIntoView(row);
                break;
            }
        }
        next.Click += (_, _) => Jump(1);
        prev.Click += (_, _) => Jump(-1);
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key != Key.F3 || bars.IsChecked != true || restore != null) return;
            Jump(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            e.Handled = true;
        };
        var actions = Row(play, solo, score, soften, undo);
        void Decide(bool accept)
        {
            if (restore == null) return;
            int index = Selection();
            if (accept) edits.Push((index, restore));
            else restore();
            before = null;
            restore = null;
            actions.IsVisible = true;
            Fill(index);
            Rate();
            measured.Text = accept ? "Kept in the draft. Apply in the editor to save." : "Bar correction discarded.";
        }
        keep.Click += (_, _) => Decide(true);
        discard.Click += (_, _) => Decide(false);
        a.Click += (_, _) => Hear(false, before);
        b.Click += (_, _) => Hear(false);
        soften.Click += (_, _) =>
        {
            int index = Selection();
            var old = take.Left.Copy();
            restore = take.Soften(index);
            if (restore == null)
            {
                status.Text = "No safe improvement for this bar. The draft is unchanged.";
                return;
            }
            before = new Mix { Gain = take.Mix.Gain, Clips = [.. take.Mix.Clips.Select(c => c == take.Left ? old : c)] };
            int improved = take.Bars()[index].Score;
            actions.IsVisible = false;
            Enable();
            measured.Text = $"Bar {index + 1} fit {ratings[index].Score} → {improved}/100. Compare A and B. Closing discards this trial.";
            if (session.Active) Hear(false);
        };
        undo.Click += (_, _) =>
        {
            if (!edits.TryPop(out var edit)) return;
            edit.Revert();
            bars.IsChecked = true;
            Fill(edit.Bar);
            Rate();
            measured.Text = "Bar restored. Re-evaluate to refresh the stereo comparison.";
        };
        list.DoubleTapped += (_, _) => Hear(false);
        play.Click += (_, _) => Hear(false);
        solo.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => { session.Stop(); status.Text = ""; };
        score.Click += async (_, _) => await ListenAndRate();
        ToolTip.SetTip(ruler, "Click an event marker or a bar to hear it. Gold marks the selection.");
        ToolTip.SetTip(grades, "Estimated from beat attacks, low-end coverage, compatible pitches, fader levels and simultaneous voices. A higher number is better.");
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 7,
            Children =
            {
                Row(bars, move, title),
                ruler, list, Row(actions, ab, stop), status, grades,
                new TextBlock { Text = "Estimates use beat patterns and faders. The stereo test measures both decks.", FontSize = 12, Foreground = Brush.Parse(Colours.Soft) },
                measured, DialogButtons(dialog, "Close")
            }
        };
        dialog.Closed += (_, _) => { pending.Cancel(); session.Stop(); restore?.Invoke(); };
        var shown = dialog.ShowDialog(owner);
        if (evaluate) await ListenAndRate();
        await shown;
    }

    private sealed class DjEventRuler : Control
    {
        internal DjMoment[] Items { get; set; } = [];
        internal DjBar[] Ratings { get; set; } = [];
        internal Action<int>? Choose { get; set; }
        internal int Bars { get; set; }
        internal int Selected { get; set; } = -1;

        public override void Render(DrawingContext dc)
        {
            dc.FillRectangle(Brush.Parse("#0B1018"), new Rect(Bounds.Size));
            for (int i = 0; i <= Bars; i++)
                dc.FillRectangle(Brushes.DimGray, new Rect((Bounds.Width - 1) * i / Bars, 0, 1, Bounds.Height));
            foreach (var bar in Ratings)
            {
                double w = (Bounds.Width - 1) / Bars, h = 2 + bar.Score * 0.28;
                var colour = bar.Score < 70 ? Brushes.IndianRed : bar.Score < 90 ? Brushes.Orange : Brushes.MediumSeaGreen;
                dc.FillRectangle(colour, new Rect((bar.Number - 1) * w + 1, Bounds.Height - h, Math.Max(1, w - 2), h));
            }
            if (Ratings.Length == 0)
            {
                foreach (var item in Items)
                {
                    double x = 2 + item.Fraction * (Bounds.Width - 5);
                    if (item.Incoming > 0) dc.FillRectangle(Brushes.MediumSeaGreen, new Rect(x - 2, 4, 5, 12));
                    if (item.Outgoing > 0) dc.FillRectangle(Brushes.DeepSkyBlue, new Rect(x - 2, 20, 5, 12));
                    if (item.Incoming + item.Outgoing == 0) dc.FillRectangle(Brushes.Orange, new Rect(x - 2, 10, 5, 16));
                }
            }
            if ((uint)Selected < Items.Length)
                dc.FillRectangle(Brushes.Gold, new Rect(1 + Items[Selected].Fraction * (Bounds.Width - 5), 0, 3, Bounds.Height));
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (Items.Length == 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            double x = e.GetPosition(this).X;
            double part = (x - 2) / Math.Max(1, Bounds.Width - 5);
            int index = Ratings.Length > 0
                ? Math.Clamp((int)(x * Ratings.Length / Math.Max(1, Bounds.Width - 1)), 0, Ratings.Length - 1)
                : Enumerable.Range(0, Items.Length).MinBy(i => Math.Abs(Items[i].Fraction - part));
            Choose?.Invoke(index);
            e.Handled = true;
        }
    }
}
