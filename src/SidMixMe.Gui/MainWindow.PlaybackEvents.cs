using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal void ShowPlaybackEvents(Window owner)
    {
        var dialog = PanelWindow("Playback events", 652);
        var title = new TextBlock { FontWeight = FontWeight.SemiBold };
        var events = new ListBox { Name = "PlaybackGaps", Height = Math.Clamp(ClientSize.Height - 390, 108, 183) };
        var detail = new TextBlock { Name = "GapDetails", TextWrapping = TextWrapping.Wrap };
        var go = new Button { Content = "Go to", Name = "GapSeek" };
        var refresh = new Button { Content = "Refresh" };
        (PlaybackGap Gap, string Output)[] rows = [];

        void Select()
        {
            go.IsEnabled = false;
            if ((uint)events.SelectedIndex >= rows.Length)
            {
                detail.Text = "No buffer underruns recorded. Use Refresh after playback.";
                return;
            }
            var (gap, output) = rows[events.SelectedIndex];
            bool current = gap.Revision == _document.Revision && gap.Source == PlaybackSource.Timeline &&
                !_document.IsEditing && gap.Seconds <= _document.Player.Plan.Length;
            go.IsEnabled = current;
            string queued = $"{gap.Queued * 1000d / Player.SampleRate:F1} ms queued before refill";
            detail.Text = $"{output} · {gap.Device}  ·  {gap.Callbacks} short callback(s)\n" +
                $"{queued}  ·  {gap.Target} ms target\n" +
                $"{gap.Renders} render workers  ·  {gap.Analysis} analysis workers  ·  {gap.Exports} exports" +
                (current ? "" : "\nPosition belongs to a preview or an earlier mix.");
        }

        void Load()
        {
            var main = _document.Player;
            var cue = _document.Monitor;
            var recent = main.Events.Snapshot().Select(g => (Gap: g, Output: "Main"));
            if (cue != main) recent = recent.Concat(cue.Events.Snapshot().Select(g => (g, "Headphones")));
            rows = [.. recent.OrderByDescending(row => row.Gap.Utc)];
            title.Text = $"Recent buffer underruns  ·  {rows.Length} events  ·  Newest first";
            events.ItemsSource = rows.Select(row =>
            {
                var g = row.Gap;
                string missing = g.Milliseconds is double ms ? $"{ms:0.##} ms missing" : "Duration unavailable";
                return $"{g.Utc.ToLocalTime():HH:mm:ss.fff}   ·   {row.Output}   ·   {g.Source} {TimelineView.Clock(g.Seconds, true)}   ·   {missing}";
            }).ToArray();
            events.SelectedIndex = rows.Length > 0 ? 0 : -1;
            Select();
        }

        events.SelectionChanged += (_, _) => Select();
        refresh.Click += (_, _) => Load();
        go.Click += (_, _) =>
        {
            Select();
            if (!go.IsEnabled) return;
            double seconds = rows[events.SelectedIndex].Gap.Seconds;
            dialog.Close();
            if (owner != this) owner.Close();
            Seek(seconds);
            Timeline.Focus();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                title, events, new ScrollViewer { Content = detail, Height = 88 },
                new TextBlock { Text = "The device filled missing frames with silence. These readings describe playback, not the exported audio.",
                    TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft), FontSize = 12 },
                DialogButtons(dialog, "Close", refresh, go)
            }
        };
        Load();
        _ = dialog.ShowDialog(owner);
    }
}
