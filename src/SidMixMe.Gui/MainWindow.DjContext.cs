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
        internal bool FinishedPass => _pass?.Wrapped == true;

        internal bool CanContinue()
        {
            if (_output != null && _output != _document.Monitor || _pass?.Error != null)
            {
                string message = _pass?.Error ?? "Audio output changed. Start the preview again.";
                Stop();
                _problem(message);
                return false;
            }
            return _stop.IsEnabled;
        }

        internal void ListenEarly(Player.PreviewSlice slice, ComparePoint cue)
        {
            Stop();
            _output = _document.Monitor;
            _pass = _output.Preview(null, new Player.PreviewProgram(slice with { Cue = cue, Tag = "Quick cue" }), _mono.IsChecked == true);
            _stop.IsEnabled = true;
        }

        public async void Hear(MixInspection result, double from, double to, ComparePoint? cue = null, string? label = null, double gain = 1)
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
                // Capture allocates a private PCM slice. Level matching is strictly
                // for this preview and never changes the render or report.
                if (gain != 1 && clip.Captured is { } pcm)
                    for (int i = 0; i < pcm.Length; i++) pcm[i] *= (float)gain;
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

        internal void Stop()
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
        IReadOnlyList<DjAlternative>? drafts = null, int selected = 0, Action<int>? useDraft = null)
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
        var cancel = new Button { Content = "Cancel check", Name = "ContextCancel" };
        var blind = new Button { Content = "Blind…", Name = "ContextBlind", IsEnabled = false, IsVisible = switches.IsVisible };
        ToolTip.SetTip(blind, "Compare completed measurements anonymously. Wait for more takes for a wider choice.");
        ToolTip.SetTip(cancel, "Stop measuring. Finished takes and the current preview remain available.");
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
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { hear, stop, mono, cancel, blind } },
                new TextBlock { Text = "Includes layers, ducking, effects, gain and limiting. Preview mutes are excluded. Switch takes to hear the same beat.",
                    FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) },
                DialogButtons(dialog, "Close")
            }
        };
        dialog.Closed += (_, _) => { clock.Stop(); source.Cancel(); loop.Dispose(); };
        var shown = dialog.ShowDialog(owner);
        using var early = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool finished = false;
        var results = new MixInspection?[versions.Count];
        try
        {
            var reporter = new Progress<(string Text, double Value)>(p =>
            {
                if (token.IsCancellationRequested || finished) return;
                if (!hear.IsEnabled) summary.Text = p.Text;
                progress.Value = p.Value;
            });
            var passages = versions.Select(v =>
            {
                var range = PreviewRange(v.Target);
                return new MixExport.Passage(new Mix { Clips = [.. v.Mix.Clips.Select(c => c.Copy())], Gain = v.Mix.Gain },
                    new(range.From, range.To));
            }).ToArray();
            blind.Click += async (_, _) =>
            {
                loop.Stop();
                var ready = versions.Index().Where(p => results[p.Index] != null).Select(p =>
                    new BlindTake(p.Index, p.Item.Label, p.Item.Target, results[p.Index]!, passages[p.Index].Range,
                        p.Index == 0 ? null : drafts![p.Index - 1])).ToArray();
                if (ready.Length < 2) return;
                int? winner = await CompareBlind(dialog, ready);
                if (winner is > 0 && dialog.IsVisible && useDraft != null)
                {
                    dialog.Close();
                    useDraft(winner.Value - 1);
                }
            };
            var cues = versions.Select((v, i) => ComparePoint.For(v.Target, passages[i].Range.To)).ToArray();
            List<(double At, string Message)> points = [];
            bool filling = false;
            void Select()
            {
                if (filling || (uint)list.SelectedIndex >= points.Count) return;
                var point = points[list.SelectedIndex];
                layers.Text = $"{point.Message}    ·    {results[chosen]!.Context(point.At)}";
                ToolTip.SetTip(layers, layers.Text);
            }
            void Fill(int index, double? focus)
            {
                filling = true;
                chosen = index;
                var take = versions[index];
                var range = passages[index].Range;
                var report = results[index]!.Report;
                header.Text = $"{take.Label}   ·   {take.Target.Title}   ·   {take.Target.FadeIn?.Dj?.Style ?? "Timeline"}   ·   " +
                    $"{TimelineView.Clock(range.From, true)} – {TimelineView.Clock(range.To, true)}";
                foreach (var (i, button) in buttons.Index())
                {
                    button.IsEnabled = i != index && results[i] != null;
                    string detail = results[i] is { } result ? $"{result.Report.Issues.Count} warnings" : token.IsCancellationRequested ? "Cancelled" : "Checking…";
                    ToolTip.SetTip(button, $"{versions[i].Target.FadeIn?.Dj?.Style ?? "Timeline"} · {detail}");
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
                loop.Hear(results[chosen]!, Math.Max(range.From, at - 2), Math.Min(range.To, at + 3),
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
                if (loop.CanContinue()) Hear();
            }
            list.SelectionChanged += (_, _) => Select();
            foreach (var (i, button) in buttons.Index()) button.Click += (_, _) => Switch(i);
            list.DoubleTapped += (_, _) => Hear();
            if (switches.IsVisible) clock.Start();
            int first = chosen;
            var chosenClip = versions[first].Target;
            double entryTime = chosenClip.FadeIn is { } startMark ? MixDocument.PlaceOf(chosenClip, startMark.From) : chosenClip.Start;
            Player.PreviewSlice? quick = null;
            cancel.Click += (_, _) =>
            {
                cancel.IsEnabled = false;
                cancel.Content = "Check cancelled";
                source.Cancel();
                if (results[first] == null) summary.Text = quick == null
                    ? "Check cancelled before the first result."
                    : "Quick cue only. Full mix measurements cancelled.";
                foreach (var (index, button) in buttons.Index())
                    if (results[index] == null) ToolTip.SetTip(button, "Cancelled");
            };
            hear.Click += (_, _) =>
            {
                if (results[chosen] != null) Hear();
                else if (quick != null) loop.ListenEarly(quick, cues[first]);
            };

            async Task Cue()
            {
                try
                {
                    var section = passages[first].Range;
                    var region = new MixRange(Math.Max(section.From, entryTime - 2), Math.Min(section.To, entryTime + 3));
                    if (region.To - region.From < 0.05) return;
                    var cue = await MixExport.ListenEarly(passages[first] with { Range = region }, _document.Stems, early.Token);
                    if (early.IsCancellationRequested || results[first] != null) return;
                    quick = cue;
                    hear.Content = "Hear entry";
                    hear.IsEnabled = true;
                    summary.Text = $"{versions[first].Label} · Approximate quick cue with a short lead-in. Full mix measurements are pending.";
                }
                catch (OperationCanceledException) when (early.IsCancellationRequested) { }
                catch (Exception ex) when (DjPreview.Recoverable(ex))
                {
                    // A preview is optional. The verified inspection reports
                    // any underlying source error, even if it finishes later.
                }
            }

            void Available(int index, MixInspection inspection)
            {
                if (token.IsCancellationRequested || results[index] != null) return;
                results[index] = inspection;
                blind.IsEnabled = results.Count(r => r != null) > 1;
                if (index == first)
                {
                    early.Cancel();
                    bool playing = quick != null && loop.CanContinue();
                    quick = null;
                    hear.Content = "Hear selection";
                    hear.IsEnabled = true;
                    Fill(first, playing ? entryTime : null);
                    if (playing) Hear();
                    return;
                }
                if (results[first] == null) return; // Fill will enable already finished comparisons.
                buttons[index].IsEnabled = true;
                ToolTip.SetTip(buttons[index], $"{versions[index].Target.FadeIn?.Dj?.Style ?? "Timeline"} · {inspection.Report.Issues.Count} warnings");
            }

            var listen = Cue();
            var delivery = new Progress<(int Index, MixInspection Item)>(p => Available(p.Index, p.Item));
            try
            {
                var complete = await MixExport.InspectTogether(passages, _document.Stems,
                    (step, value) => ((IProgress<(string, double)>)reporter).Report((step, value)), token,
                    (index, item) => ((IProgress<(int, MixInspection)>)delivery).Report((index, item)), first);
                token.ThrowIfCancellationRequested();
                Available(first, complete[first]);
                for (int i = 0; i < complete.Length; i++) Available(i, complete[i]);
                progress.Value = 1;
            }
            finally
            {
                finished = true;
                early.Cancel();
                await listen;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (!token.IsCancellationRequested) summary.Text = $"Cannot check this passage. {e.GetBaseException().Message}"; }
        finally { cancel.IsEnabled = false; }
        await shown;
    }
}
