using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async void RecordMoves(Clip? clip, double cursor)
    {
        if (clip == null || _document.IsEditing || Blend.Protected(_document.Mix).Contains(clip))
        {
            Say("Select an unlocked timeline tune first.");
            return;
        }
        var dialog = PanelWindow("Record automation", 720);
        var voices = Enumerable.Range(0, clip.Tracks.Count).Where(i => i % 4 != 3).ToArray();
        string[] lanes = ["Volume", "Bass", "Mid", "Treble", "Filter", "Tempo",
            .. voices.Select(i => $"SID {i / 4 + 1} · Voice {i % 4 + 1}")];
        var lane = new ComboBox { Name = "TakeLane", ItemsSource = lanes, SelectedIndex = 0, Width = 180 };
        var mode = new ComboBox { Name = "TakeMode", ItemsSource = Enum.GetNames<RecordMode>(), SelectedIndex = 0, Width = 126 };
        var slider = new Slider { Name = "TakeValue", Width = 510, SmallChange = 1, LargeChange = 10, Minimum = -100, Maximum = 200 };
        var readout = new TextBlock { FontSize = 17, VerticalAlignment = VerticalAlignment.Center };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 36 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 36 };
        var range = _document.Mix.Range;
        double end = MixPlan.EndOf(clip);
        bool inRange = range != null && Math.Min(range.To, end) - Math.Max(range.From, clip.Start) >= 0.05;
        var selection = new CheckBox { Content = "Project range", IsEnabled = inRange, IsChecked = inRange };
        var snap = new CheckBox { Content = "Snap to beats", IsEnabled = clip.Bpm != null, Name = "TakeSnap" };
        var smooth = new CheckBox { Content = "Smooth", Name = "TakeSmooth" };
        var keep = new Button { Content = "Keep", Name = "TakeKeep" };
        var start = new Button { Content = "Record" };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var apply = new Button { Content = "Apply", IsEnabled = false };
        var undo = new Button { Content = "Reset" };
        var original = new Button { Content = "A · Original" };
        var edited = new Button { Content = "B · Take" };
        var graph = new TakeCurveView { Name = "TakeGraph", Tune = clip, Focusable = true, Height = 96 };
        var all = new Button { Content = "All" };
        var points = Label("");
        var left = TimeBox("TakeFrom");
        var right = TimeBox("TakeTo");
        var widthDown = new Button { Content = "−", Name = "TakeNarrow" };
        var widthUp = new Button { Content = "+", Name = "TakeWiden" };
        var heightDown = new Button { Content = "−", Name = "TakeLower" };
        var heightUp = new Button { Content = "+", Name = "TakeRaise" };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        using var session = new DraftLoop(_document);
        var compare = new PreviewSwitch(session);
        var monitor = _document.Monitor;
        CancellationTokenSource? preparation = null;
        Player.PreviewPass? pass = null;
        LiveTake? take = null;
        Mix mix = new();
        Clip draft = clip.Copy();
        Curve raw = new();
        TimeMap map = new(draft.Speed, draft.Tempo);
        ClipSound[] sounds = [];
        double from = 0, to = 0, first = 0, last = 0, position = 0;
        bool moving = false, dirty = false, adjusting = false, recording = false, blocked = false;
        PatternLane Lane() => (PatternLane)Math.Clamp(lane.SelectedIndex, 0, (int)PatternLane.Voices);
        int Track() => lane.SelectedIndex < 6 ? -1 : voices[lane.SelectedIndex - 6];
        RecordMode Mode() => (RecordMode)mode.SelectedIndex;
        Curve Target(Clip c) => LiveTake.Target(c, Lane(), Track());
        static NumericUpDown TimeBox(string name) => new()
        {
            Name = name, Width = 166, Minimum = 0, Increment = 0.01m, FormatString = "0.000"
        };
        static TextBlock Label(string s) => new() { Text = s, VerticalAlignment = VerticalAlignment.Center };
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            foreach (var control in controls) row.Children.Add(control);
            return row;
        }
        void Instructions()
        {
            info.Text = Mode() switch
            {
                RecordMode.Touch => "Touch writes while moving the slider. Drag across the graph to select a punch range or drag a white point to move the group.",
                RecordMode.Latch => "Latch holds each move until you stop. Drag across the graph to select a range. Use arrows to nudge the selected points.",
                _ => "Write replaces the whole punch range. Set the starting value first. Stopping early holds the last value until punch-out."
            };
        }
        void SetOptions(bool enabled)
        {
            graph.IsEnabled = left.IsEnabled = right.IsEnabled = mode.IsEnabled = all.IsEnabled = enabled;
            original.IsEnabled = compare.Controls.IsEnabled = enabled;
            stop.IsEnabled = !enabled || session.Active;
        }
        bool Protected(CurveSelection area) => Lane() == PatternLane.Tempo && (clip.ProtectTempo ||
            new[] { clip.FadeIn, clip.FadeOut }.Any(f => f?.Tempo is { } g &&
                g.From <= area.To + 0.005 && g.To >= area.From - 0.005));

        // Stage changes privately. Only Apply writes to the document and its undo stack.
        void ShowCurve()
        {
            if (recording || adjusting) return;
            var span = graph.Selection;
            blocked = Protected(span);
            int count = span.Count(raw);
            graph.Draft = blocked ? raw : span.Process(clip, raw, snap.IsChecked == true, smooth.IsChecked == true);
            graph.InvalidateVisual();
            adjusting = true;
            left.Value = (decimal)span.From;
            right.Value = (decimal)span.To;
            adjusting = false;
            points.Text = $"{span.Count(graph.Draft)} points · {span.To - span.From:0.##} s";
            bool changed = !graph.Original.Points.SequenceEqual(graph.Draft.Points);
            lane.IsEnabled = !changed;
            selection.IsEnabled = !changed && inRange;
            smooth.IsEnabled = !blocked;
            snap.IsEnabled = !blocked && clip.Bpm != null;
            keep.IsEnabled = !blocked && count > 0 && (smooth.IsChecked == true || snap.IsChecked == true);
            heightDown.IsEnabled = heightUp.IsEnabled = !blocked && count > 0;
            widthDown.IsEnabled = widthUp.IsEnabled = !blocked && count >= 2;
            apply.IsEnabled = edited.IsEnabled = undo.IsEnabled = changed;
            start.IsEnabled = !blocked && span.To - span.From >= 0.05;
            status.Text = blocked ? "Tempo protected. Choose a range outside automatic glides or remove tempo protection." :
                changed ? "Grey = original · Blue = take. Apply commits all edits in one step. Reset discards the take." :
                "Punch times are in tune seconds including repeats. Drag an empty area to select. Shift-click extends the selection.";
        }
        void Reset()
        {
            if (mode.SelectedIndex < 0 || lane.SelectedIndex < 0 || recording) return;
            session.Stop();
            stop.IsEnabled = false;
            adjusting = true;
            snap.IsChecked = smooth.IsChecked = false;
            double begin = selection.IsChecked == true ? Math.Max(clip.Start, range!.From) :
                cursor >= clip.Start && cursor < end - 0.05 ? cursor : clip.Start;
            double finish = selection.IsChecked == true ? Math.Min(end, range!.To) : end;
            graph.ResetRange(new(MixDocument.PositionIn(clip, begin) ?? clip.In,
                MixDocument.PositionIn(clip, finish) ?? clip.Out));
            graph.Lane = Lane();
            graph.Original = Target(clip);
            raw = graph.Original.Copy();
            var limits = LiveTake.Bounds(Lane());
            slider.Minimum = limits.Min * 100;
            slider.Maximum = limits.Max * 100;
            slider.Value = raw.At(graph.Visible.From, limits.Neutral) * 100;
            readout.Text = $"{slider.Value:0}%";
            adjusting = false;
            Instructions();
            ShowCurve();
        }
        void Hear(bool b)
        {
            if (recording) return;
            var sample = clip.Copy();
            Target(sample).Points = [.. graph.Draft.Points];
            var preview = new Mix { Gain = _document.Mix.Gain,
                Clips = [.. _document.Mix.Clips.Select(c => c == clip ? sample : c)] };
            double a = graph.Selection.From, z = graph.Selection.To;
            if (z - a < 0.2) { a = Math.Max(clip.In, a - 2); z = Math.Min(clip.Out, z + 2); }
            PreviewSwitch.Region Region(Mix mix, Clip target)
                => new(mix, MixDocument.PlaceOf(target, a), MixDocument.PlaceOf(target, z), target);
            compare.Play(b, Region(_document.Mix, clip), edited.IsEnabled ? Region(preview, sample) : null);
            stop.IsEnabled = session.Active;
        }
        session.Status = message =>
        {
            if (message.Length > 0) status.Text = message;
            stop.IsEnabled = session.Active || recording;
        };
        void UpdateAudition()
        {
            if (session.Active) Hear(edited.IsEnabled && compare.HearingB);
        }
        void RangeChanged()
        {
            if (adjusting || recording || left.Value == null || right.Value == null) return;
            double a = Math.Clamp((double)left.Value, graph.Visible.From, graph.Visible.To);
            double b = Math.Clamp((double)right.Value, graph.Visible.From, graph.Visible.To);
            graph.Selection = new(Math.Min(a, b), Math.Max(a, b));
            ShowCurve();
            UpdateAudition();
        }
        void Transform(CurveSelection selected, Curve source, double dt, double dv, double width, double height)
        {
            if (recording || Protected(selected)) return;
            var result = selected.Transform(source, Lane(), graph.Visible.From, graph.Visible.To, dt, dv, width, height, out var span);
            if (Protected(new(Math.Min(selected.From, span.From), Math.Max(selected.To, span.To)))) return;
            adjusting = true;
            snap.IsChecked = smooth.IsChecked = false;
            adjusting = false;
            raw = result;
            graph.Selection = span;
            ShowCurve();
        }
        void Scale(double width, double height)
        {
            Transform(graph.Selection, graph.Draft, 0, 0, width, height);
            UpdateAudition();
        }
        graph.SelectRange = span => { graph.Selection = span; ShowCurve(); };
        graph.Shift = (selected, source, dt, dv) => Transform(selected, source, dt, dv, 1, 1);
        graph.Released = UpdateAudition;
        left.ValueChanged += (_, _) => RangeChanged();
        right.ValueChanged += (_, _) => RangeChanged();
        all.Click += (_, _) => graph.SelectAll();
        keep.Click += (_, _) =>
        {
            raw = graph.Draft.Copy();
            adjusting = true;
            snap.IsChecked = smooth.IsChecked = false;
            adjusting = false;
            ShowCurve();
        };
        widthDown.Click += (_, _) => Scale(0.9, 1);
        widthUp.Click += (_, _) => Scale(1.1, 1);
        heightDown.Click += (_, _) => Scale(1, 0.9);
        heightUp.Click += (_, _) => Scale(1, 1.1);
        void Modifier()
        {
            if (adjusting || recording) return;
            ShowCurve();
            UpdateAudition();
        }
        snap.IsCheckedChanged += (_, _) => Modifier();
        smooth.IsCheckedChanged += (_, _) => Modifier();
        original.Click += (_, _) => Hear(false);
        edited.Click += (_, _) => Hear(true);
        undo.Click += (_, _) => Reset();
        void Finish(string? error = null)
        {
            timer.Stop();
            preparation?.Cancel();
            if (pass != null) monitor.Stop();
            pass = null;
            moving = false;
            _document.Stems.HoldPreview(dialog, null);
            if (error == null && take is { Started: true })
            {
                take.Render(draft, Mode() == RecordMode.Write ? last : position, false, false);
                raw = Target(draft).Copy();
            }
            take = null;
            recording = false;
            graph.Position = null;
            SetOptions(true);
            ShowCurve();
            if (error != null) status.Text = error;
        }
        void Sample()
        {
            if (pass == null) return;
            take!.Move(position, slider.Value / 100);
            dirty = true;
        }
        void Release()
        {
            if (moving) Sample();
            moving = false;
            take?.Lift();
        }
        void Publish()
        {
            if (take!.Started) take.Render(draft, last, false, false, monitor: true);
            graph.Draft = Target(draft);
            var plan = MixPlan.FromSounds(mix, sounds);
            map = plan.Clips.First(c => c.Clip.Id == draft.Id).Time;
            pass = monitor.Preview(pass, from, to, plan, null);
            dirty = false;
        }
        async Task BeginTake()
        {
            if (recording || !start.IsEnabled) return;
            session.Stop();
            var basis = clip.Copy();
            Target(basis).Points = [.. raw.Points];
            (first, last) = graph.Selection;
            from = MixDocument.PlaceOf(basis, first);
            to = MixDocument.PlaceOf(basis, last);
            if (to - from < 0.05) { status.Text = "Choose a longer punch range."; return; }
            if (clip.Mute || _document.Mix.Clips.Any(c => c.Solo) && !clip.Solo)
            {
                status.Text = "This tune is silent. Check mute and solo on the timeline.";
                return;
            }
            recording = true;
            SetOptions(false);
            start.IsEnabled = apply.IsEnabled = edited.IsEnabled = undo.IsEnabled = false;
            lane.IsEnabled = selection.IsEnabled = snap.IsEnabled = smooth.IsEnabled = keep.IsEnabled = false;
            widthDown.IsEnabled = widthUp.IsEnabled = heightDown.IsEnabled = heightUp.IsEnabled = false;
            status.Text = "Preparing monitor…";
            monitor.Stop();
            _document.Stems.Audition(null);
            draft = basis.Copy();
            position = first;
            take = new(basis, Lane(), Track(), Mode(), first, last);
            using var work = preparation = new CancellationTokenSource();
            try
            {
                mix = new Mix
                {
                    Gain = _document.Mix.Gain,
                    Clips = [.. _document.Mix.Clips.Where(c => c == clip || !c.Mute && (!clip.Solo || c.Solo) &&
                        c.Start < to && MixPlan.EndOf(c) > from).Select(c => c == clip ? draft : c.Copy())]
                };
                var source = mix.Clips.ToArray();
                if (Lane() == PatternLane.Tempo)
                {
                    var plain = draft.Copy();
                    plain.Speed = 1;
                    plain.Tempo = new();
                    source[mix.Clips.IndexOf(draft)] = plain;
                    // Keep the monitor clock stable even if the recorded tempo
                    // lengthens the punch. Actual stop follows the updated map.
                    to = from + (last - first) / TimeMap.MinTempo + 0.05;
                }
                _document.Stems.HoldPreview(dialog, source);
                sounds = await _document.Stems.FinalSounds(source, null, work.Token);
                if (work.IsCancellationRequested) return;
                if (Mode() == RecordMode.Write)
                {
                    take.Move(first, slider.Value / 100);
                    take.Lift();
                }
                Publish();
                status.Text = "Recording…";
                slider.Focus();
                timer.Start();
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex) { if (!work.IsCancellationRequested) Finish(ex.Message); }
            finally { if (preparation == work) preparation = null; }
        }
        timer.Tick += (_, _) =>
        {
            if (pass == null) return;
            if (pass.Error is { } error) { Finish(error); return; }
            if (!monitor.IsLooping) return;
            double heard = monitor.Position;
            double offset = draft.Start - map.ToHeard(draft.In);
            double endAt = offset + map.ToHeard(last);
            bool done = pass.Wrapped || heard >= endAt;
            position = done ? last : Math.Clamp(map.ToArranged(heard - offset), position, last);
            if (moving) Sample();
            if (done) { Finish(); return; }
            if (dirty) Publish();
            graph.Position = position;
            graph.InvalidateVisual();
            status.Text = $"Recording · {TimelineView.Clock(heard, true)} / {TimelineView.Clock(endAt, true)}";
        };
        start.Click += async (_, _) => await BeginTake();
        stop.Click += (_, _) =>
        {
            if (recording) { Release(); Finish(); }
            else { session.Stop(); ShowCurve(); }
        };
        apply.Click += (_, _) =>
        {
            if (!apply.IsEnabled || recording || !_document.Mix.Clips.Contains(clip)) return;
            session.Stop();
            _document.Edit(() => Target(clip).Points = [.. graph.Draft.Points], $"Record {lanes[lane.SelectedIndex]}");
            dialog.Close();
        };
        mode.SelectionChanged += (_, _) => Instructions();
        lane.SelectionChanged += (_, _) => Reset();
        selection.IsCheckedChanged += (_, _) => Reset();
        slider.AddHandler(PointerReleasedEvent, (_, _) => Release(), RoutingStrategies.Tunnel, handledEventsToo: true);
        slider.AddHandler(PointerCaptureLostEvent, (_, _) => Release(), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        slider.AddHandler(KeyUpEvent, (_, _) => Release(), RoutingStrategies.Bubble, handledEventsToo: true);
        slider.LostFocus += (_, _) => Release();
        slider.ValueChanged += (_, _) =>
        {
            readout.Text = $"{slider.Value:0}%";
            if (pass != null) moving = true;
            Sample();
        };
        ToolTip.SetTip(graph, "Drag a range for punch-in and punch-out. Drag a point or nudge with arrows. Shift-click extends. Ctrl+A selects all.");
        ToolTip.SetTip(left, "Punch-in in arranged tune seconds, before tempo changes");
        ToolTip.SetTip(right, "Punch-out in arranged tune seconds, before tempo changes");
        ToolTip.SetTip(widthDown, "Compress selected points in time by 10%");
        ToolTip.SetTip(widthUp, "Spread selected points in time by 10%");
        ToolTip.SetTip(heightDown, "Reduce selected values by 10% (tempo around 100%)");
        ToolTip.SetTip(heightUp, "Increase selected values by 10% (tempo around 100%)");
        ToolTip.SetTip(keep, "Keep snap and smoothing in the draft before selecting another range.");
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 6, Children =
            {
                Row(lane, mode, selection), info, graph,
                Row(Label("Punch in"), left, Label("Out"), right, all, points),
                Row(Label("Time"), widthDown, widthUp, Label("Level"), heightDown, heightUp, snap, smooth, keep),
                Row(slider, readout), compare.Controls, status,
                DialogButtons(dialog, "Cancel", original, edited, start, stop, undo, apply)
            }
        } };
        dialog.Closed += (_, _) =>
        {
            session.Stop();
            timer.Stop();
            preparation?.Cancel();
            if (pass != null) monitor.Stop();
            pass = null;
            _document.Stems.HoldPreview(dialog, null);
        };
        Reset();
        await dialog.ShowDialog(this);
    }
}
