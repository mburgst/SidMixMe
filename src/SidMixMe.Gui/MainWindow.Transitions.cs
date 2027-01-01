using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void ShowTransitions()
    {
        var pairs = Blend.Transitions(_document.Mix);
        if (pairs.Count == 0) { Say("Add at least two tunes to review their transition."); return; }
        var dialog = PanelWindow("Transitions", 745);
        var rows = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 14, 0) };
        var frozen = Blend.Protected(_document.Mix);
        static string Tempo(Clip c) => c.Bpm is double bpm ? $"{bpm:F1}" : "—";
        foreach (TransitionInfo pair in pairs)
        {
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
                Text = $"{reviewed}{TimelineView.Clock(clip.Start, false)}    {pair.From.Title}  →  {clip.Title}",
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
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
                            [Grid.ColumnProperty] = 1, Children = { dj, assist, edit, loop }
                        }
                    }
                }
            });
        }
        var guide = new Button { Content = "Guided check…", Classes = { "accent" } };
        guide.Click += (_, _) => { dialog.Close(); GuidedCheck(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12, Children =
            {
                new TextBlock { Text = $"{pairs.Count} transitions  ·  {pairs.Count(p => p.HasIssue)} to review  ·  Original tempos shown" },
                new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Min(460, ClientSize.Height - 175) },
                DialogButtons(dialog, "Close", guide)
            }
        };
        _ = dialog.ShowDialog(this);
    }
}
