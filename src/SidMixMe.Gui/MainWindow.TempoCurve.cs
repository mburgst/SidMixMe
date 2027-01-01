using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async Task<bool> EditTempoCurve(Window owner, Clip clip)
    {
        var source = _document.Mix;
        long revision = _document.Revision;
        bool Valid() => _document.Mix == source && _document.Revision == revision && !_document.IsEditing &&
            source.Clips.Contains(clip) && !clip.ProtectTempo && !Blend.Protected(source).Contains(clip);
        if (!Valid()) return false;
        int cap = _document.Options.MaxTempoPercent;
        var edit = new TempoCurveEdit(clip, cap);
        var dialog = PanelWindow("Tempo curve", 774);
        var plot = new TempoCurveView(edit) { Name = "TempoPlot", Height = 155, ClipToBounds = true, Focusable = true };
        var shape = new ComboBox { Name = "TempoRamp", ItemsSource = new[] { "Linear", "Ease out", "S-curve" }, Width = 108, SelectedIndex = 0 };
        var draw = new Button { Content = "Draw ramp" };
        ToolTip.SetTip(draw, "Replace the points between the first and last selected points.");
        var reset = new Button { Content = "Original" };
        ToolTip.SetTip(reset, "Return the selected points to original playback speed.");
        var remove = new Button { Content = "Delete" };
        var revert = new Button { Content = "Revert draft" };
        var full = new CheckBox { Content = "50–200%" };
        var a = new Button { Content = "A · Current" };
        var b = new Button { Content = "B · Edited" };
        var stop = new Button { Content = "Stop" };
        var apply = new Button { Content = "Apply", Classes = { "accent" } };
        var number = new TextBox { Name = "PointBpm", Width = 80, MaxLength = 8 };
        var set = new Button { Content = "Set BPM" };

        static TextBlock Text(string text, string colour = Colours.Text) => new()
        {
            Text = text, Foreground = Brush.Parse(colour), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MinHeight = 18
        };
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var item in controls) row.Children.Add(item);
            return row;
        }
        var detail = Text("", Colours.Accent);
        var limit = Text("");
        var status = Text("", Colours.Soft);
        using var session = new DraftLoop(_document);
        var compare = new PreviewSwitch(session);
        session.Status = s => status.Text = s;

        var placement = new TempoPlacement(source, clip);
        string[] anchors = placement.Handover is double mark
            ? ["Start", "End", $"Handover · {TimelineView.Clock(mark, true)}"] : ["Start", "End"];
        var hold = new ComboBox { Name = "HoldTime", ItemsSource = anchors, Width = 172, SelectedIndex = 0 };
        var ripple = new CheckBox { Name = "ShiftLater", Content = "Move later tunes" };
        ToolTip.SetTip(hold, "Keep this point at its project time. Handover holds the start of the outgoing fade or the end of the incoming fade.");
        ToolTip.SetTip(ripple, "Keep the start fixed and move following tunes and their samples by the duration change.");
        var extent = Text("", Colours.Soft);
        extent.Name = "TempoPlacement";
        extent.Width = 358;
        var left = Text("");
        var right = Text("");
        left.Name = "TempoPrevious";
        right.Name = "TempoNext";
        left.Width = right.Width = 364;
        static void Neighbour(TextBlock label, Clip? other, bool before, double? was, double? now)
        {
            static string Spacing(double? gap) => gap switch
            {
                > 0.0005 => $"Gap {gap:0.##}s",
                < -0.0005 => $"Overlap {-gap:0.##}s",
                _ => "Joined"
            };
            label.Foreground = Brush.Parse(now > 0.0005 ? Colours.Bad : Math.Abs((now - was) ?? 0) > 0.0005 ? Colours.Warning : Colours.Soft);
            if (other == null) { label.Text = before ? "First tune" : "Last tune"; return; }
            var bpm = TempoReading.At(other, before ? other.Out : other.In).Current;
            string speed = bpm.HasValue ? $"{bpm:0.#} BPM" : "No grid";
            label.Text = (before ? "← " : "→ ") + Spacing(now) + $"  ·  {speed}  ·  {other.Title}";
            ToolTip.SetTip(label, $"{other.Title}  ·  {speed}\n{Spacing(was)} → {Spacing(now)}");
        }
        TempoPlacement.Plan Position() => placement.Prepare(edit.Draft, (TempoAnchor)hold.SelectedIndex, ripple.IsChecked == true);

        void Listen(bool edited)
        {
            if (!Valid()) { session.Stop(); status.Text = "Project changed. Reopen this editor."; return; }
            var plan = Position();
            if (plan.Error != null) { session.Stop(); status.Text = plan.Error; return; }
            var draft = placement.Preview(edit.Draft, plan);
            var target = draft.Clips[source.Clips.IndexOf(clip)];
            double lo = edit.Selected ? edit.Points[edit.First].At : clip.In;
            double hi = edit.HasRange ? edit.Points[edit.Last].At : lo;
            PreviewSwitch.Region Region(Mix mix, Clip c)
            {
                double from = Math.Max(0, MixDocument.PlaceOf(c, lo) - 2);
                return new(mix, from, Math.Max(from + 10, MixDocument.PlaceOf(c, hi) + 2), c);
            }
            compare.Play(edited, Region(source, clip), Region(draft, target));
        }

        // Coalesce intermediate pointer edits. Keep the current sound running
        // while dragging and give playback priority over speculative work.
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        refresh.Tick += (_, _) =>
        {
            refresh.Stop();
            if (session.Active) Listen(compare.HearingB);
        };
        void Update()
        {
            plot.InvalidateVisual();
            bool changed = edit.Changed;
            var plan = Position();
            plot.HoldAt = hold.SelectedIndex == (int)TempoAnchor.Handover ? placement.Handover : null;
            ripple.IsEnabled = placement.Next != null && hold.SelectedIndex == 0;
            Neighbour(left, placement.Previous, true, placement.LeftGap, plan.LeftGap);
            Neighbour(right, placement.Next, false, placement.RightGap, plan.RightGap);
            extent.Text = plan.Error ?? $"{TimelineView.Clock(plan.Start, true)} – {TimelineView.Clock(plan.End, true)}" +
                (plan.Shift != 0 ? $"  ·  later {plan.Shift:+0.00;-0.00}s" : "");
            ToolTip.SetTip(extent, extent.Text);
            extent.Foreground = Brush.Parse(plan.Error == null ? Colours.Accent : Colours.Bad);
            revert.IsEnabled = changed;
            apply.IsEnabled = changed && plan.Error == null;
            a.IsEnabled = b.IsEnabled = plan.Error == null;
            if (plan.Error != null && session.Active) session.Stop();
            reset.IsEnabled = remove.IsEnabled = edit.Selected;
            draw.IsEnabled = edit.HasRange;
            double? basis = Beats.Tempo(clip, edit.At);
            double factor = edit.Selected ? edit.Points[edit.Focus].Value * edit.Scale : edit.Draft.Tempo.At(edit.At) * edit.Scale;
            set.IsEnabled = number.IsEnabled = edit.Selected && basis > 0;
            number.Text = set.IsEnabled ? $"{basis * factor:0.##}" : "";
            string location = TimelineView.Clock(edit.At, true);
            detail.Text = !edit.Selected ? "Select a point or add one to begin." :
                $"{edit.Last - edit.First + 1} selected   ·   {location}   ·   {factor * 100:0.##}%   ·   " +
                (Blend.AutomaticAt(edit.Draft, edit.At) ? "Automatic" : "Manual");
            bool outside = edit.Points.Any(p => p.At >= clip.In && p.At <= clip.Out && edit.Outside(p.Value * edit.Scale)) ||
                edit.Outside(edit.Draft.Tempo.At(clip.In) * edit.Scale) || edit.Outside(edit.Draft.Tempo.At(clip.Out) * edit.Scale);
            limit.Foreground = Brush.Parse(outside ? Colours.Bad : Colours.Soft);
            int limitValue = clip.TempoLimit ?? cap;
            string policy = clip.Directional?.Describe(limitValue) ?? (limitValue > 0 ? $"±{limitValue}%" : "Unlimited");
            limit.Text = $"Automatic limits  {policy}    ·    " + (outside ?
                "Outside limits in red. Manual edits are kept." : "Blue circles are manual. Amber squares are automatic.");
            if (!session.Active) return;
            refresh.Stop();
            refresh.Start();
        }
        plot.Update = Update;
        hold.SelectionChanged += (_, _) =>
        {
            if (hold.SelectedIndex != 0) ripple.IsChecked = false;
            Update();
        };
        ripple.IsCheckedChanged += (_, _) => Update();
        full.IsCheckedChanged += (_, _) => plot.Fit(full.IsChecked == true);
        draw.Click += (_, _) => { edit.Ramp(shape.SelectedIndex); Update(); };
        reset.Click += (_, _) => { edit.Original(); Update(); };
        remove.Click += (_, _) => { edit.Remove(); Update(); };
        revert.Click += (_, _) => { edit.Revert(); plot.Fit(full.IsChecked == true); Update(); };
        set.Click += (_, _) =>
        {
            if (!edit.Selected || Beats.Tempo(clip, edit.At) is not double basis) return;
            if (!double.TryParse(number.Text?.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out double bpm) || !(bpm / basis is >= 0.5 and <= 2))
            { status.Text = "Enter 50–200% of original BPM."; return; }
            edit.Move(edit.Selection(), 0, bpm / basis - edit.Points[edit.Focus].Value * edit.Scale);
            plot.Fit(full.IsChecked == true);
            Update();
        };
        a.Click += (_, _) => { refresh.Stop(); Listen(false); };
        b.Click += (_, _) => { refresh.Stop(); Listen(true); };
        stop.Click += (_, _) => { refresh.Stop(); session.Stop(); };
        bool applied = false;
        apply.Click += (_, _) =>
        {
            if (!Valid()) { status.Text = "Project changed. Reopen this editor."; return; }
            var plan = Position();
            if (!edit.Changed || plan.Error != null) return;
            session.Stop();
            _document.Edit(() => placement.Apply(edit.Draft, plan), "Edit tempo curve");
            applied = true;
            dialog.Close();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 7, Children =
            {
                Text(clip.Title + "   ·   Original speed = 100%   ·   Arranged time"),
                Text("Click or Insert to add. Shift-click to extend. Drag to move. Use arrows to select and adjust.", Colours.Soft),
                Row(left, right),
                plot, limit, detail,
                Row(Text("Hold"), hold, ripple, extent),
                Row(number, set, shape, draw, reset, remove, full),
                Row(a, b, stop, compare.Controls),
                status, DialogButtons(dialog, "Cancel", revert, apply)
            }
        };
        plot.Fit(false);
        Update();
        try { await dialog.ShowDialog(owner); }
        finally { refresh.Stop(); }
        return applied;
    }
}
