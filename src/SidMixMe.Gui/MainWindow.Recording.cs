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
        var dialog = PanelWindow("Record automation", 500);
        var voices = Enumerable.Range(0, clip.Tracks.Count).Where(i => i % 4 != 3).ToArray();
        string[] lanes = ["Volume", "Bass", "Mid", "Treble", "Filter", "Tempo",
            .. voices.Select(i => $"SID {i / 4 + 1} · Voice {i % 4 + 1}")];
        var lane = new ComboBox { Name = "TakeLane", ItemsSource = lanes, SelectedIndex = 0, Width = 205 };
        var mode = new ComboBox { Name = "TakeMode", ItemsSource = Enum.GetNames<RecordMode>(), SelectedIndex = 0, Width = 152 };
        var slider = new Slider { Name = "TakeValue", SmallChange = 1, LargeChange = 10, Minimum = -100, Maximum = 200 };
        var readout = new TextBlock { FontSize = 17 };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 46 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 42 };
        var range = _document.Mix.Range;
        double end = MixPlan.EndOf(clip);
        bool inRange = range != null && Math.Min(range.To, end) - Math.Max(range.From, clip.Start) >= 0.05;
        var selection = new CheckBox { Content = "Project range", IsEnabled = inRange, IsChecked = inRange };
        var snap = new CheckBox { Content = "Snap to beats", IsEnabled = clip.Bpm != null };
        var smooth = new CheckBox { Content = "Smooth" };
        var start = new Button { Content = "Record" };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var apply = new Button { Content = "Apply", IsEnabled = false };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        var monitor = _document.Monitor;
        CancellationTokenSource? preparation = null;
        Player.PreviewPass? pass = null;
        LiveTake? take = null;
        Mix mix = new();
        Clip draft = clip.Copy();
        ClipSound[] sounds = [];
        double from = 0, to = 0, first = 0, last = 0, position = 0;
        bool moving = false, dirty = false;
        PatternLane Lane() => (PatternLane)Math.Clamp(lane.SelectedIndex, 0, (int)PatternLane.Voices);
        int Track() => lane.SelectedIndex < 6 ? -1 : voices[lane.SelectedIndex - 6];
        RecordMode Mode() => (RecordMode)mode.SelectedIndex;
        void Reset()
        {
            if (mode.SelectedIndex < 0 || lane.SelectedIndex < 0) return;
            take = null;
            apply.IsEnabled = false;
            from = selection.IsChecked == true ? Math.Max(clip.Start, range!.From) :
                cursor >= clip.Start && cursor < end - 0.05 ? cursor : clip.Start;
            to = selection.IsChecked == true ? Math.Min(end, range!.To) : end;
            first = MixDocument.PositionIn(clip, from) ?? clip.In;
            last = MixDocument.PositionIn(clip, to) ?? clip.Out;
            bool blocked = Lane() == PatternLane.Tempo && (clip.ProtectTempo ||
                new[] { clip.FadeIn, clip.FadeOut }.Any(f => f?.Tempo is { } g && g.From <= last && g.To >= first));
            start.IsEnabled = !blocked && to - from >= 0.05;
            slider.Minimum = Lane() == PatternLane.Filter ? -100 : Lane() == PatternLane.Tempo ? 50 : 0;
            slider.Maximum = Lane() == PatternLane.Filter ? 100 : 200;
            slider.Value = LiveTake.Target(clip, Lane(), Track()).At(first, Lane() == PatternLane.Filter ? 0 : 1) * 100;
            readout.Text = $"{slider.Value:0}%";
            status.Text = blocked ? "Tempo protected. Choose a range outside tempo glides or disable original tempo protection." :
                $"{TimelineView.Clock(from, true)} – {TimelineView.Clock(to, true)} · {clip.Title}";
            info.Text = Mode() switch
            {
                RecordMode.Touch => "Move the slider or use arrow keys. Releasing it returns to the previous curve.",
                RecordMode.Latch => "The first movement starts writing. The last value holds until you stop.",
                _ => "Set a starting value. Write replaces the whole range, holding the last value if you stop early."
            };
        }
        void Enable(bool ready)
        {
            start.IsEnabled = mode.IsEnabled = lane.IsEnabled = ready;
            selection.IsEnabled = ready && inRange;
            stop.IsEnabled = !ready;
        }
        void Finish(string? error = null)
        {
            timer.Stop();
            preparation?.Cancel();
            if (pass != null) monitor.Stop();
            pass = null;
            moving = false;
            _document.Stems.HoldPreview(dialog, null);
            Enable(true);
            apply.IsEnabled = error == null && take?.Started == true;
            status.Text = error ?? (apply.IsEnabled ? "Take ready. Apply keeps it as one editable curve. Record retries." : "No movement recorded.");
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
            pass = monitor.Preview(pass, from, to, MixPlan.FromSounds(mix, sounds), null);
            dirty = false;
        }
        async Task BeginTake()
        {
            Enable(false);
            apply.IsEnabled = false;
            status.Text = "Preparing monitor…";
            monitor.Stop();
            _document.Stems.Audition(null);
            draft = clip.Copy();
            position = first;
            take = new(clip, Lane(), Track(), Mode(), first, last);
            using var work = preparation = new CancellationTokenSource();
            try
            {
                bool solo = _document.Mix.Clips.Any(c => c.Solo);
                if (clip.Mute || solo && !clip.Solo)
                {
                    Finish("This tune is silent. Check mute and solo on the timeline.");
                    return;
                }
                mix = new Mix
                {
                    Gain = _document.Mix.Gain,
                    Clips = [.. _document.Mix.Clips.Where(c => !c.Mute && (!solo || c.Solo) &&
                        c.Start < to && MixPlan.EndOf(c) > from).Select(c => c == clip ? draft : c.Copy())]
                };
                var source = mix.Clips.ToArray();
                if (Lane() == PatternLane.Tempo)
                {
                    var plain = draft.Copy();
                    plain.Speed = 1;
                    plain.Tempo = new();
                    source[mix.Clips.IndexOf(draft)] = plain;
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
            bool done = pass.Wrapped || heard >= Math.Min(to, MixDocument.PlaceOf(draft, last));
            position = done ? last : Math.Clamp(MixDocument.PositionIn(draft, heard) ?? position, position, last);
            if (moving) Sample();
            if (done) { Finish(); return; }
            if (dirty) Publish();
            status.Text = $"Recording · {TimelineView.Clock(heard, true)} / {TimelineView.Clock(to, true)}";
        };
        start.Click += async (_, _) => await BeginTake();
        stop.Click += (_, _) => { Release(); Finish(); };
        apply.Click += (_, _) =>
        {
            if (take?.Started != true || !_document.Mix.Clips.Contains(clip)) return;
            _document.Edit(() => take.Render(clip, Mode() == RecordMode.Write ? last : position,
                snap.IsChecked == true, smooth.IsChecked == true), $"Record {lanes[lane.SelectedIndex]}");
            dialog.Close();
        };
        mode.SelectionChanged += (_, _) => Reset();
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
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { lane, mode } },
                info, slider, readout,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { selection, snap, smooth } },
                status, DialogButtons(dialog, "Cancel", start, stop, apply)
            }
        } };
        dialog.Closed += (_, _) => { Finish(); _document.Stems.Keep(_document.Mix.Clips); };
        Reset();
        await dialog.ShowDialog(this);
    }
}
