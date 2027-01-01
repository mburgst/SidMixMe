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

        public async void Hear(MixInspection result, double from, double to)
        {
            Stop();
            if (to - from < 0.05) return;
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
                _pass = output.Preview(null, new Player.PreviewProgram(clip), _mono.IsChecked == true);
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

    internal async void ShowDjContext(Window owner, Mix mix, Clip target)
    {
        var dialog = PanelWindow("Check in mix", 624);
        var (from, to) = PreviewRange(target);
        var summary = new TextBlock { Name = "ContextSummary", Text = "Preparing the rendered transition…",
            TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var progress = new ProgressBar { Height = 6, Maximum = 1 };
        var list = new ListBox { Name = "ContextFindings", Height = 145 };
        var layers = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis, MinHeight = 52 };
        var hear = new Button { Content = "Hear selection", Name = "ContextHear", IsEnabled = false };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var mono = new CheckBox { Content = "Mono", Name = "ContextMono" };
        using var source = new CancellationTokenSource();
        var token = source.Token;
        using var loop = new InspectionLoop(_document, stop, mono, text => layers.Text = text);
        var header = new TextBlock { Text = $"Into {target.Title}   ·   {TimelineView.Clock(from, true)} – {TimelineView.Clock(to, true)}",
            FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8, Children =
            {
                header, summary, progress, list, layers,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { hear, stop, mono } },
                new TextBlock { Text = "Includes layers, ducking, effects, master gain and limiter. Warnings are estimates.",
                    FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) },
                DialogButtons(dialog, "Close")
            }
        };
        dialog.Closed += (_, _) => { source.Cancel(); loop.Dispose(); };
        var shown = dialog.ShowDialog(owner);
        try
        {
            var reporter = new Progress<(string Text, double Value)>(p =>
            {
                if (token.IsCancellationRequested || hear.IsEnabled) return;
                summary.Text = p.Text;
                progress.Value = p.Value;
            });
            var snapshot = new Mix { Clips = [.. mix.Clips.Select(c => c.Copy())], Gain = mix.Gain };
            var result = await MixExport.Inspect(snapshot, _document.Stems,
                (step, value) => ((IProgress<(string, double)>)reporter).Report((step, value)), token, new(from, to));
            token.ThrowIfCancellationRequested();
            var report = result.Report;
            progress.Value = 1;
            string level = report.Lufs is double lufs ? $"{lufs:F1} LUFS" : "Silence";
            summary.Text = $"{level}   ·   Limiter max {report.ReductionDb:F1} dB   ·   {report.Issues.Count} warning(s) in this passage";
            var points = report.Issues.Select(i => (i.At, i.Message)).ToList();
            double entry = target.FadeIn is { } mark ? MixDocument.PlaceOf(target, mark.From) : target.Start;
            points.Add((entry, "Entry"));
            if (target.FadeIn is { } fade)
            {
                if (fade.Dj?.BassAt is double at)
                    points.Add((MixDocument.PlaceOf(target, fade.From + at * (fade.To - fade.From)), "Bass change"));
                points.Add((MixDocument.PlaceOf(target, fade.To), "End of transition"));
            }
            list.ItemsSource = points.Select(p => $"{TimelineView.Clock(p.At, true)}    {p.Message}").ToArray();
            void Select()
            {
                if (list.SelectedIndex < 0) return;
                var point = points[list.SelectedIndex];
                layers.Text = $"{point.Message}    ·    {result.Context(point.At)}";
                ToolTip.SetTip(layers, layers.Text);
            }
            void Hear()
            {
                if (list.SelectedIndex < 0) return;
                double at = points[list.SelectedIndex].At;
                loop.Hear(result, Math.Max(from, at - 2), Math.Min(to, at + 3));
            }
            list.SelectionChanged += (_, _) => Select();
            list.SelectedIndex = 0;
            hear.IsEnabled = true;
            hear.Click += (_, _) => Hear();
            list.DoubleTapped += (_, _) => Hear();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) summary.Text = $"Cannot check this passage. {e.GetBaseException().Message}"; }
        await shown;
    }
}
