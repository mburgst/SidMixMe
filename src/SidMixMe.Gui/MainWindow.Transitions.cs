using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using SidMixMe.Audio;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private sealed record TransitionEvent(double At, Clip? Clip, TransitionInfo? Pair, MasterIssue? Silence = null);

    private void ShowTransitions()
    {
        var mix = _document.Mix;
        var pairs = Blend.Transitions(mix);
        var samples = mix.Clips.Where(c => c.Sample != null).OrderBy(c => c.Start).ToArray();
        if (pairs.Count + samples.Length == 0) { Say("Add at least two tunes to review their transition."); return; }
        var dialog = PanelWindow("Transitions", 800);
        var hosts = mix.Decks.ToLookup(c => c.Id);
        var frozen = Blend.Protected(mix);
        var mode = new ComboBox { Name = "TransitionMode", Width = 172,
            ItemsSource = new[] { "Main transitions", "Samples", "All events", "Gaps & silence" }, SelectedIndex = pairs.Count > 0 ? 0 : 1 };
        var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush.Parse(Colours.Soft) };
        var scan = new Button { Content = "Check silence", Name = "ScanSilence" };
        ToolTip.SetTip(scan, "Render all tracks, effects and limiter to find at least one second of silence in the actual mix.");
        var main = pairs.Select(t => new TransitionEvent(t.GapAt ?? t.To.Start, t.To, t)).ToArray();
        var layers = samples.Select(c => new TransitionEvent(c.Start, c, null)).ToArray();
        TransitionEvent[]? silence = null;
        static string Tempo(Clip c) => c.Bpm is double bpm ? $"{bpm:F1}" : "—";
        void Go(TransitionEvent item)
        {
            dialog.Close();
            if (item.Clip is { } clip)
            {
                _document.Select(clip);
                Timeline.Reveal(clip);
            }
            Seek(item.At);
            Timeline.Focus();
        }
        Control CreateRow(TransitionEvent item)
        {
            var jump = new Button { Content = "Go to" };
            jump.Click += (_, _) => Go(item);
            if (item.Pair is not { } pair)
            {
                string heading, detail;
                if (item.Silence is { } quiet)
                {
                    heading = "Measured silence";
                    detail = $"{quiet.Duration:0.0} s   ·   after effects and limiting";
                }
                else
                {
                    var sample = item.Clip!;
                    var link = sample.Sample!;
                    string host = hosts[link.HostId].FirstOrDefault()?.Title ?? "Host unavailable";
                    heading = $"{host}   ·   {sample.Title}";
                    detail = (link.Layer ? "Layer" : $"Voice exchange · V{link.HostVoice}") +
                        $"   ·   lane {sample.Lane + 1}   ·   {MixPlan.EndOf(sample) - sample.Start:0.##} s" +
                        (sample.Mute ? "   ·   muted" : "");
                }
                var text = new TextBlock { Text = $"{TimelineView.Clock(item.At, true)}    {heading}", FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush.Parse(item.Silence == null ? Colours.Accent : Colours.Warning) };
                ToolTip.SetTip(text, text.Text);
                Grid.SetColumn(jump, 1);
                return new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10, Margin = new Thickness(12, 6),
                    Children =
                    {
                        new StackPanel { Spacing = 4, Children = { text, new TextBlock { Text = detail } } },
                        jump
                    }
                };
            }
            var clip = pair.To;
            bool locked = frozen.Contains(pair.From) || frozen.Contains(clip);
            var edit = new Button { Content = locked ? "Locked" : "Edit", IsEnabled = !locked };
            var loop = new Button { Content = "Loop" };
            var assist = new Button { Content = "Compare…", IsEnabled = !locked };
            var dj = new Button { Content = "DJ style…", IsEnabled = !locked };
            dj.Click += (_, _) => { dialog.Close(); EditDjStyle(pair); };
            ToolTip.SetTip(assist, "Transition assistant · Compare alternative fades or find a bridge.");
            assist.Click += async (_, _) =>
            {
                dialog.Close();
                await CompareTransitions(pair, this);
            };
            ToolTip.SetTip(edit, locked ? "Unlock the tunes and transition first." : "Edit this transition and compare it with the original.");
            edit.Click += (_, _) =>
            {
                dialog.Close();
                if (!Blend.CanEdit(_document.Mix, pair.From, clip))
                {
                    Say("This transition changed. Open Transitions again.");
                    return;
                }
                var editor = new TransitionWindow(_document, pair, ClientSize);
                editor.Applied += message =>
                {
                    _document.Select(clip);
                    Timeline.Reveal(clip);
                    Say(message);
                };
                editor.Closed += (_, _) => Prioritize();
                _ = editor.ShowDialog(this);
            };
            loop.Click += (_, _) =>
            {
                dialog.Close();
                _document.Select(clip);
                Timeline.Reveal(clip);
                Timeline.Focus();
                HearLoop(clip);
            };
            string type = pair.Kind switch
            {
                TransitionKind.Matched => "Beat matched", TransitionKind.Faded => "Free fade",
                TransitionKind.Sequential => "Cut", TransitionKind.HardCut => "Hard cut", _ => "Manual"
            };
            if (clip.Transition is { Shape: not TransitionShape.HardCut } local)
                type += $"  ·  {TransitionWindow.ShapeName(local.Shape)}";
            var loops = DjMix.LoopVoices(pair.From).ToArray();
            if (clip.FadeIn?.Dj is { } decision)
                type += $"  ·  {decision.Style}  ·  {decision.Tempo}" +
                    (decision.MissingAudio ? "  ·  Audio unavailable · Retry audio" :
                     decision.Previews > 0 ? $"  ·  {decision.Previews} stereo previews" : "  ·  Pattern ranking");
            if (_document.Options.DjMix && (pair.From.Analysis == null || clip.Analysis == null))
                type += "  ·  Analysis missing · DJ style → Retry audio";
            if (loops.Length > 0)
                type += "  ·  DJ Mix · loop " + string.Join(" + ", loops.Select(v => $"V{v}"));
            else if (clip.FadeIn?.Automatic is { } automatic)
                type += $"  ·  Auto {Blend.AutoName(automatic)}";
            if (clip.FadeIn?.Voice is { } voice)
                type += $"  ·  {TransitionWindow.VoiceName(voice.Mode)}";
            string reviewed = TransitionReview.Approved(_document.Mix, pair) ? "✓  " : "";
            var title = new TextBlock
            {
                Text = $"{reviewed}{TimelineView.Clock(item.At, true)}    {pair.From.Title}  →  {clip.Title}",
                TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold
            };
            ToolTip.SetTip(title, title.Text);
            return new Border
            {
                Background = Brush.Parse(Colours.Panel), CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 9),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10,
                    Children =
                    {
                        new StackPanel
                        {
                            Spacing = 4, Children =
                            {
                                title, new TextBlock
                                {
                                    Text = $"{Tempo(pair.From)} → {Tempo(clip)} BPM  ·  {type}" + (pair.HasIssue ? $"  ·  {pair.Reason}" : ""),
                                    Foreground = Brush.Parse(pair.HasIssue ? Colours.Warning : Colours.Soft), TextWrapping = TextWrapping.Wrap
                                }
                            }
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
                            [Grid.ColumnProperty] = 1, Children = { dj, assist, edit, loop, jump }
                        }
                    }
                }
            };
        }
        var rows = new ListBox
        {
            Name = "TransitionEvents", Height = Math.Min(400, ClientSize.Height - 220),
            // Avalonia can clear a recycled container before assigning the next event.
            ItemTemplate = new FuncDataTemplate<TransitionEvent>((item, _) => item == null ? new Border() : CreateRow(item), false)
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(rows, ScrollBarVisibility.Disabled);
        void Fill()
        {
            TransitionEvent[] items = mode.SelectedIndex switch
            {
                1 => layers,
                2 => [.. main.Concat(layers).Concat(silence ?? []).OrderBy(t => t.At)],
                3 => silence ?? [.. main.Where(t => t.Pair?.GapAt != null)],
                _ => main
            };
            info.Text = $"{pairs.Count} main   ·   {samples.Length} samples   ·   {pairs.Count(p => p.HasIssue)} to review";
            rows.ItemsSource = items;
            rows.SelectedIndex = -1;
            if (items.Length > 0) rows.ScrollIntoView(0);
            status.Text = mode.SelectedIndex switch
            {
                1 => "Each sample is shown with its host tune. Go to selects it on the timeline.",
                3 when silence == null => $"{items.Length} uncovered handovers. Check silence measures the audio across every lane.",
                3 => $"{items.Length} measured silent passages of at least one second. Deliberate breaks can appear here.",
                _ => "Original tempos shown. Go to jumps to the handover or the start of a gap."
            };
        }
        var revision = _document.Revision;
        CancellationTokenSource? active = null;
        dialog.Closed += (_, _) => active?.Cancel();
        scan.Click += async (_, _) =>
        {
            if (active != null) { active.Cancel(); return; }
            using var work = active = new CancellationTokenSource();
            scan.Content = "Cancel scan";
            status.Text = "Preparing full mix…";
            try
            {
                var copy = new Mix { Clips = [.. mix.Clips.Select(c => c.Copy())], Gain = mix.Gain };
                IProgress<(string Task, double Done)> progress = new Progress<(string Task, double Done)>(p =>
                {
                    if (active == work && !work.IsCancellationRequested)
                        status.Text = $"{p.Task}   ·   {p.Done:P0}";
                });
                var (report, _) = await MixExport.Check(copy, _document.Stems, (t, d) => progress.Report((t, d)), work.Token);
                work.Token.ThrowIfCancellationRequested();
                if (mix != _document.Mix || revision != _document.Revision) { status.Text = "Mix changed. Reopen Transitions."; return; }
                Navigator.SetReport(report, null, revision);
                silence = [.. report.Issues.Where(i => i.Kind == MasterProblem.Silence)
                    .Select(i => new TransitionEvent(i.At, null, null, i))];
                mode.SelectedIndex = 3;
                Fill();
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { status.Text = "Scan cancelled."; }
            catch (Exception e)
            {
                status.Text = $"Cannot check silence. {e.GetBaseException().Message}";
                ToolTip.SetTip(status, status.Text);
            }
            finally { active = null; scan.Content = "Check silence"; }
        };
        mode.SelectionChanged += (_, _) => Fill();
        Fill();
        var guide = new Button { Content = "Guided check…", Classes = { "accent" }, IsEnabled = pairs.Count > 0 };
        guide.Click += (_, _) => { dialog.Close(); GuidedCheck(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { mode, info } },
                rows, status, DialogButtons(dialog, "Close", scan, guide)
            }
        };
        _ = dialog.ShowDialog(this);
    }
}
