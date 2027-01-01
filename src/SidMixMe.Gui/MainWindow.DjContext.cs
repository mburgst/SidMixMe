using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    // One owner per dialog. A stale background render cannot launch a loop
    // after changing selections, closing the dialog or unplugging headphones.
    private sealed class InspectionLoop : IDisposable
    {
        private readonly MixDocument _document;
        private readonly Button _stop;
        private readonly CheckBox _mono;
        private readonly Action<string> _problem;
        private CancellationTokenSource? _active;
        private Player? _output;
        private Player.PreviewPass? _pass;

        internal InspectionLoop(MixDocument document, Button stop, CheckBox mono, Action<string> problem)
        {
            (_document, _stop, _mono, _problem) = (document, stop, mono, problem);
            stop.Click += (_, _) => Stop();
            mono.IsCheckedChanged += (_, _) => { if (_pass != null) _pass.Mono = mono.IsChecked == true; };
            ToolTip.SetTip(mono, "Listen to the same passage summed to mono. Exports remain stereo.");
        }

        internal string? Hearing => _pass?.Audible as string;

        public async void Hear(MixInspection result, double from, double to, ComparePoint? cue = null, string? label = null)
        {
            if (cue.HasValue && _output == _document.Monitor) _active?.Cancel();
            else Stop();
            if (to - from < 0.05) { Stop(); return; }
            var output = _document.Monitor;
            using var work = new CancellationTokenSource();
            _active = work;
            _stop.IsEnabled = true;
            try
            {
                var clip = await Task.Run(() => result.Capture(new(from, to), work.Token), work.Token);
                if (work.IsCancellationRequested) return;
                if (output != _document.Monitor)
                {
                    Stop();
                    _problem("Audio output changed. Start the preview again.");
                    return;
                }
                _output = output;
                _pass = output.Preview(_pass, new Player.PreviewProgram(clip with { Cue = cue, Tag = label }), _mono.IsChecked == true);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (work.IsCancellationRequested) return;
                Stop();
                _problem(ex.GetBaseException().Message);
            }
            finally { if (_active == work) _active = null; }
        }

        private void Stop()
        {
            _active?.Cancel();
            _output?.Stop();
            _output = null;
            _pass = null;
            _stop.IsEnabled = false;
        }

        public void Dispose() => Stop();
    }

    internal async void ShowDjContext(Window owner, Mix mix, Clip target,
        IReadOnlyList<DjAlternative>? drafts = null, int selected = 0)
    {
        var dialog = PanelWindow("Check in mix", 670);
        var versions = new List<(Mix Mix, Clip Target, string Label)> { (mix, target, "Current") };
        if (drafts != null)
            foreach (var (i, take) in drafts.Index())
                versions.Add((take.Mix, take.Right, $"Draft {i + 1}"));
        int chosen = drafts is { Count: > 0 } ? Math.Clamp(selected + 1, 1, versions.Count - 1) : 0;
        var switches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = versions.Count > 1 };
        var hearing = new TextBlock { Name = "ContextPlaying", VerticalAlignment = VerticalAlignment.Center, Width = 140 };
        var buttons = versions.Select((v, i) => new Button { Content = v.Label, Name = $"ContextTake{i}", IsEnabled = false }).ToArray();
        foreach (var button in buttons) switches.Children.Add(button);
        switches.Children.Add(hearing);
        var summary = new TextBlock { Name = "ContextSummary", Text = "Preparing the rendered transition…",
            TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var progress = new ProgressBar { Height = 6, Maximum = 1 };
        var list = new ListBox { Name = "ContextFindings", Height = 128 };
        var layers = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis, MinHeight = 52 };
        var hear = new Button { Content = "Hear selection", Name = "ContextHear", IsEnabled = false };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var mono = new CheckBox { Content = "Mono", Name = "ContextMono" };
        using var source = new CancellationTokenSource();
        var token = source.Token;
        using var loop = new InspectionLoop(_document, stop, mono, text => layers.Text = text);
        var header = new TextBlock { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var clock = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        clock.Tick += (_, _) => hearing.Text = loop.Hearing is { } heard ? $"Hearing {heard}" : "";
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8, Children =
            {
                header, switches, summary, progress, list, layers,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { hear, stop, mono } },
                new TextBlock { Text = "Includes layers, ducking, effects, gain and limiting. Preview mutes are excluded. Switch takes to hear the same beat.",
                    FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) },
                DialogButtons(dialog, "Close")
            }
        };
        dialog.Closed += (_, _) => { clock.Stop(); source.Cancel(); loop.Dispose(); };
        var shown = dialog.ShowDialog(owner);
        try
        {
            var reporter = new Progress<(string Text, double Value)>(p =>
            {
                if (token.IsCancellationRequested || hear.IsEnabled) return;
                summary.Text = p.Text;
                progress.Value = p.Value;
            });
            var passages = versions.Select(v =>
            {
                var range = PreviewRange(v.Target);
                return new MixExport.Passage(new Mix { Clips = [.. v.Mix.Clips.Select(c => c.Copy())], Gain = v.Mix.Gain },
                    new(range.From, range.To));
            }).ToArray();
            var results = await MixExport.InspectTogether(passages, _document.Stems,
                (step, value) => ((IProgress<(string, double)>)reporter).Report((step, value)), token);
            token.ThrowIfCancellationRequested();
            progress.Value = 1;
            var cues = versions.Select((v, i) => ComparePoint.For(v.Target, passages[i].Range.To)).ToArray();
            List<(double At, string Message)> points = [];
            bool filling = false;
            void Select()
            {
                if (filling || (uint)list.SelectedIndex >= points.Count) return;
                var point = points[list.SelectedIndex];
                layers.Text = $"{point.Message}    ·    {results[chosen].Context(point.At)}";
                ToolTip.SetTip(layers, layers.Text);
            }
            void Fill(int index, double? focus)
            {
                filling = true;
                chosen = index;
                var take = versions[index];
                var range = passages[index].Range;
                var report = results[index].Report;
                header.Text = $"{take.Label}   ·   {take.Target.Title}   ·   {take.Target.FadeIn?.Dj?.Style ?? "Timeline"}   ·   " +
                    $"{TimelineView.Clock(range.From, true)} – {TimelineView.Clock(range.To, true)}";
                foreach (var (i, button) in buttons.Index())
                {
                    button.IsEnabled = i != index;
                    ToolTip.SetTip(button, $"{versions[i].Target.FadeIn?.Dj?.Style ?? "Timeline"} · {results[i].Report.Issues.Count} warnings");
                }
                string level = report.Lufs is double lufs ? $"{lufs:F1} LUFS" : "Silence";
                summary.Text = $"{level}   ·   Limiter max {report.ReductionDb:F1} dB   ·   {report.Issues.Count} warnings in this passage";
                points = [.. report.Issues.Select(i => (i.At, i.Description))];
                Clip incoming = take.Target;
                double entry = incoming.FadeIn is { } mark ? MixDocument.PlaceOf(incoming, mark.From) : incoming.Start;
                points.Add((entry, "Entry"));
                if (incoming.FadeIn is { } fade)
                {
                    if (fade.Dj?.BassAt is double at)
                        points.Add((MixDocument.PlaceOf(incoming, fade.From + at * (fade.To - fade.From)), "Bass change"));
                    points.Add((MixDocument.PlaceOf(incoming, fade.To), "End of transition"));
                }
                if (focus is double time) points.Insert(0, (time, "Comparison point"));
                list.ItemsSource = points.Select(p => $"{TimelineView.Clock(p.At, true)}    {p.Message}").ToArray();
                list.SelectedIndex = 0;
                filling = false;
                Select();
            }
            void Hear()
            {
                if ((uint)list.SelectedIndex >= points.Count) return;
                double at = points[list.SelectedIndex].At;
                var range = passages[chosen].Range;
                loop.Hear(results[chosen], Math.Max(range.From, at - 2), Math.Min(range.To, at + 3),
                    cues[chosen], versions[chosen].Label);
            }
            static PlaybackLoop WindowOf(MixRange range) => new(
                (long)Math.Round(range.From * Player.SampleRate), (long)Math.Round(range.To * Player.SampleRate));
            void Switch(int index)
            {
                double time = list.SelectedIndex < 0 ? versions[chosen].Target.Start : points[list.SelectedIndex].At;
                long frame = cues[chosen].Map((long)Math.Round(time * Player.SampleRate),
                    WindowOf(passages[chosen].Range), cues[index], WindowOf(passages[index].Range));
                Fill(index, (double)frame / Player.SampleRate);
                if (stop.IsEnabled) Hear();
            }
            list.SelectionChanged += (_, _) => Select();
            Fill(chosen, null);
            foreach (var (i, button) in buttons.Index()) button.Click += (_, _) => Switch(i);
            hear.IsEnabled = true;
            hear.Click += (_, _) => Hear();
            list.DoubleTapped += (_, _) => Hear();
            if (switches.IsVisible) clock.Start();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) summary.Text = $"Cannot check this passage. {e.GetBaseException().Message}"; }
        await shown;
    }
}
