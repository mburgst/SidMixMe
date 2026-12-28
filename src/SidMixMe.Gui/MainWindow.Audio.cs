using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private string? _reviewedSnapshot;
    private int _issues;
    private Action<RenderStatus>? _refreshAudio;
    private static readonly int[] CacheSizes = [1, 5, 10, 20, 50];

    private void WireAudio() => RenderButton.Click += (_, _) => ShowAudio();

    private void Prioritize() => _document.Stems.Prioritize(_cursor, Timeline.OffsetX,
        Timeline.OffsetX + Timeline.Bounds.Width / Timeline.Scale);

    private void PlayAt(double position)
    {
        _document.Stems.Audition(null);
        Prioritize();
        _document.Player.Play(position);
    }

    private void ShowTransitionSummary(string mode, AutoMixOptions options)
    {
        // Background beat detection also changes a transition, without making an undo step.
        if (!_document.IsEditing && !ReferenceEquals(_reviewedSnapshot, _document.Snapshot))
        {
            _reviewedSnapshot = _document.Snapshot;
            _issues = Blend.Transitions(_document.Mix).Count(t => t.HasIssue);
        }
        TransitionsButton.IsVisible = _document.Mix.Clips.Count > 1;
        TransitionsButton.Content = _issues == 0 ? "Transitions" : $"Transitions · {_issues} !";
        TransitionsButton.Foreground = Brush.Parse(_issues == 0 ? Colours.Text : Colours.Warning);
        string limit = options.MaxTempoPercent > 0 ? $"±{options.MaxTempoPercent}%  ·  " : "";
        string details = $"{limit}{options.Bars} bars{(options.SwapBass ? "  ·  Bass swap" : "")}";
        TempoHint.Text = _compact && TransitionsButton.IsVisible ? details : $"{mode}  ·  {details}";
        ToolTip.SetTip(TempoHint, $"{mode}  ·  {details}");
    }

    internal static (double From, double To) PreviewRange(Clip clip)
    {
        double begin = clip.FadeIn is { } fade ? MixDocument.PlaceOf(clip, fade.From) : clip.Start;
        double end = clip.FadeIn is { } mark ? MixDocument.PlaceOf(clip, mark.To) : begin;
        return (Math.Max(0, begin - 4), Math.Min(MixPlan.EndOf(clip), end + 4));
    }

    private void HearLoop(Clip clip)
    {
        var (from, to) = PreviewRange(clip);
        if (to - from < 0.05) { Say("This transition is too short to loop."); return; }
        _cursor = from;
        _document.Stems.Audition(null);
        ShowCursor();
        Prioritize();
        _document.Player.PlayLoop(from, to);
        Say($"Repeating {TimelineView.Clock(from, true)} – {TimelineView.Clock(to, true)}  ·  {clip.Title}  ·  Space to stop");
    }

    private void ShowTransitions()
    {
        var pairs = Blend.Transitions(_document.Mix);
        if (pairs.Count == 0) { Say("Add at least two tunes to review their transition."); return; }
        var dialog = PanelWindow("Transitions", 650);
        var rows = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 14, 0) };
        static string Tempo(Clip c) => c.Bpm is double bpm ? $"{bpm:F1}" : "—";
        foreach (TransitionInfo pair in pairs)
        {
            var clip = pair.To;
            var loop = new Button { Content = "Loop", VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 1 };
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
                TransitionKind.Sequential => "Cut", _ => "Manual"
            };
            var title = new TextBlock
            {
                Text = $"{TimelineView.Clock(clip.Start, false)}    {pair.From.Title}  →  {clip.Title}",
                TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold
            };
            ToolTip.SetTip(title, title.Text);
            rows.Children.Add(new Border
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
                        loop
                    }
                }
            });
        }
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12, Children =
            {
                new TextBlock { Text = $"{pairs.Count} transitions  ·  {pairs.Count(p => p.HasIssue)} to review  ·  Original tempos shown" },
                new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Min(460, ClientSize.Height - 175) },
                DialogButtons(dialog, "Close")
            }
        };
        _ = dialog.ShowDialog(this);
    }

    private void ShowRenderStatus()
    {
        RenderStatus status = _document.Stems.Status;
        bool busy = status.Running + status.Queued > 0;
        string text = status switch
        {
            { Total: 0 } => "Audio & cache",
            { Failed: > 0 } => $"Audio · {status.Failed} failed · {status.Ready}/{status.Total} ready",
            _ when busy || _document.PendingRender => $"{(status.HasLiveAudio || status.Ready > 0 ? "Preview" : "Rendering")} · {status.Ready}/{status.Total}",
            _ => $"Final · {status.Ready}/{status.Total}"
        };
        if (_document.Player.IsLooping) text = "Loop  ·  " + text;
        if (!Equals(RenderButton.Content, text))
        {
            RenderButton.Content = text;
            RenderButton.Foreground = Brush.Parse(status.Failed > 0 ? Colours.Bad : busy ? Colours.Warning : Colours.Text);
        }
        if (busy) Timeline.InvalidateVisual();
        _refreshAudio?.Invoke(status);
    }

    private void ShowAudio()
    {
        var dialog = PanelWindow("Audio and cache", 550);
        var counts = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var storage = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var size = new ComboBox
        {
            Name = "CacheSize", ItemsSource = CacheSizes.Select(n => $"{n} GiB").ToArray(),
            SelectedIndex = Array.IndexOf(CacheSizes, _settings.CacheGiB), Width = 110
        };
        size.SelectionChanged += (_, _) =>
        {
            if (size.SelectedIndex < 0) return;
            _settings.CacheGiB = CacheSizes[size.SelectedIndex];
            _document.Stems.CacheBytes = (long)_settings.CacheGiB << 30;
        };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 14, 0) };
        _refreshAudio = status =>
        {
            counts.Text = $"{status.Ready} of {status.Total} renders ready  ·  {status.Running} active  ·  {status.Queued} queued  ·  {status.Failed} failed";
            storage.Text = $"Disk cache {status.CacheBytes / 1048576d:N0} MiB  ·  SID recordings in memory {status.RecordingBytes / 1048576d:N1} MiB";
            detail.Text = string.Join("\n", _document.Mix.Clips.OrderBy(c => c.Start).Select(clip =>
            {
                ClipSound sound = _document.Stems.Inspect(clip);
                return $"{TimelineView.Clock(clip.Start, false)}   {clip.Title}   ·   {RenderLabel(sound)}";
            }));
        };
        dialog.Closed += (_, _) => _refreshAudio = null;
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 12, Children =
            {
                counts,
                new ScrollViewer { Content = detail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Min(360, ClientSize.Height - 290) },
                storage,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
                    { new TextBlock { Text = "Disk cache limit", VerticalAlignment = VerticalAlignment.Center }, size } },
                new TextBlock { Text = "Active files stay available even above the limit. Export waits for the final audio.", TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) },
                DialogButtons(dialog, "Close")
            }
        };
        ShowRenderStatus();
        _ = dialog.ShowDialog(this);
    }

    internal static string RenderLabel(ClipSound sound) => sound switch
    {
        { Error: { } error } => $"Failed: {error}",
        { IsFinal: true } => "Final",
        { Sound: not null } => $"Preview · {sound.Progress:P0}",
        { Progress: > 0 } => $"Rendering · {sound.Progress:P0}",
        _ => "Queued"
    };
}
