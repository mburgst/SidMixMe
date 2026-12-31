using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal static string TargetDifference(double duration, AutoMixOptions options)
    {
        if (options.TargetSeconds == 0) return "";
        double difference = duration - options.TargetSeconds;
        string delta = Math.Abs(difference) < 0.05 ? "on target" :
            (difference > 0 ? "+" : "−") + TimelineView.Clock(Math.Abs(difference), true);
        return $"  ·  Target {TimelineView.Clock(options.TargetSeconds, false)} ({delta})";
    }

    private async void ChooseTarget()
    {
        OptionsButton.Flyout?.Hide();
        var dialog = PanelWindow("Target time", 490);
        var target = _document.Options.TargetSeconds;
        var field = new TextBox { Name = "TargetMinutes", Text = target > 0 ? $"{target / 60}:{target % 60:00}" : "60:00", Width = 108 };
        var times = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (int minutes in new[] { 15, 30, 45, 60, 90 })
        {
            var choice = new Button { Content = $"{minutes} min", Padding = new Thickness(8, 4) };
            choice.Click += (_, _) => field.Text = $"{minutes}:00";
            times.Children.Add(choice);
        }
        var error = new TextBlock { Foreground = Brush.Parse(Colours.Bad), IsVisible = false, TextWrapping = TextWrapping.Wrap };
        field.TextChanging += (_, _) => error.IsVisible = false;
        var apply = new Button { Content = "Apply", IsDefault = true, Classes = { "accent" } };
        var off = new Button { Content = "No target" };
        void Set(int seconds)
        {
            _document.SetOptions(_document.Options with { TargetSeconds = seconds });
            dialog.Close();
        }
        off.Click += (_, _) => Set(0);
        apply.Click += (_, _) =>
        {
            var parts = field.Text?.Trim().Split(':') ?? [];
            int sec = 0;
            if (parts.Length is 1 or 2 && int.TryParse(parts[0], out int minutes) && minutes is >= 0 and <= 1440 &&
                (parts.Length == 1 || int.TryParse(parts[1], out sec) && sec is >= 0 and < 60) &&
                minutes * 60 + sec is > 0 and <= 86400)
                Set(minutes * 60 + sec);
            else
            {
                error.IsVisible = true;
                error.Text = "Use minutes or minutes:seconds, up to 1440:00.";
            }
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 12,
            Children =
            {
                times,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children =
                {
                    field, new TextBlock { Text = "Minutes : seconds", VerticalAlignment = VerticalAlignment.Center }
                } },
                new TextBlock { Text = "Tune limits, manual edits and locks take priority. For a longer mix, allow more time per tune or add more tunes. Hover over the setlist time to see the difference.", TextWrapping = TextWrapping.Wrap },
                error, DialogButtons(dialog, "Cancel", apply, off)
            }
        };
        await dialog.ShowDialog(this);
    }

    private async Task<bool> ReviewPlan(MixProposal result, bool update, bool quick = false)
    {
        var dialog = PanelWindow("Mix preview", 610);
        using var session = new DraftLoop(_document);
        bool sort = result.Order is not null;
        var title = sort ? "Best order   ·   Only the setlist will change" :
            update ? "Update mix   ·   Keep edits and locks" : result.Before.Clips.Count == 0 ? "Build mix" : "Rebuild all   ·   Replace the timeline";
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("1.5*,*,*"), RowSpacing = 4, ColumnSpacing = 10 };
        void Row(string label, string before, string after)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            foreach (var (index, text) in new[] { label, before, after }.Index())
            {
                var cell = new TextBlock
                {
                    Text = text, FontWeight = row == 0 ? FontWeight.SemiBold : FontWeight.Normal,
                    Foreground = Brush.Parse(index == 2 ? Colours.Accent : index == 0 ? Colours.Soft : Colours.Text)
                };
                Grid.SetColumn(cell, index);
                Grid.SetRow(cell, row);
                grid.Children.Add(cell);
            }
        }
        var a = result.Current;
        var b = result.Proposed;
        Row(sort ? "Setlist estimates" : "Timeline", "Current", "Proposed");
        Row("Duration", TimelineView.Clock(a.Duration, true), TimelineView.Clock(b.Duration, true));
        Row("Good transitions", $"{a.Good}", $"{b.Good}");
        Row("Difficult transitions", $"{a.Difficult}", $"{b.Difficult}");
        Row("Warnings", $"{a.Warnings}", $"{b.Warnings}");
        Row("Biggest tempo change", $"{a.MaxShift:P1}", $"{b.MaxShift:P1}");
        if (sort)
        {
            int pinned = result.Order!.Count(c => c.Pinned);
            Row("Pinned positions", $"{pinned}", $"{pinned}");
        }
        else Row("Protected tunes", $"{a.Locked}", $"{b.Locked}");
        string difference = TargetDifference(b.Duration, result.After.Options!);
        if (result.After.Options!.TargetSeconds is > 0 && b.Duration > result.After.Options.TargetSeconds + 1 &&
            result.After.Clips.Any(c => c.HasHighlights))
            difference += "   ·   Over target with Must Play. Adjust ranges or other limits.";
        var goal = result.After.Options!.Energy;
        var chart = new EnergyChart { Name = "ProposedEnergy", Height = 38, IsVisible = goal != null };
        if (goal != null) chart.Show(goal, result.After.Clips);
        var status = new TextBlock { Name = "DraftStatus", TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = text => status.Text = text;
        var current = new Button { Content = "Hear current" };
        var proposed = new Button { Content = "Hear proposal" };
        var stop = new Button { Content = "Stop" };
        var use = new Button { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        var list = new ComboBox
        {
            Name = "DraftTune", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = Enumerable.Range(0, Math.Max(result.Before.Clips.Count, result.After.Clips.Count)).Select(i =>
            {
                string before = result.Before.Clips.ElementAtOrDefault(i)?.Title ?? "—";
                string after = result.After.Clips.ElementAtOrDefault(i)?.Title ?? "—";
                return $"{i + 1}.  " + (before == after ? after : $"{before}   →   {after}");
            }).ToArray()
        };
        void Hear(Mix mix)
        {
            if (list.SelectedIndex < 0 || mix.Clips.ElementAtOrDefault(list.SelectedIndex) is not { } clip) return;
            var (from, to) = PreviewRange(clip);
            if (list.SelectedIndex == 0) (from, to) = (clip.Start, Math.Min(clip.Start + 15, MixPlan.EndOf(clip)));
            session.Start(mix, from, to);
        }
        list.SelectionChanged += (_, _) =>
        {
            session.Stop();
            current.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < result.Before.Clips.Count;
            proposed.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < result.After.Clips.Count;
        };
        list.SelectedIndex = result.After.Clips.Count > 1 ? 1 : 0;
        current.Click += (_, _) => Hear(result.Before);
        proposed.Click += (_, _) => Hear(result.After);
        stop.Click += (_, _) => session.Stop();
        use.Click += (_, _) => dialog.Close(true);
        var choose = new Button { Content = "Choose transitions…", IsVisible = !sort && !quick && update && result.Before.Decks.Skip(1).Any() };
        choose.Click += async (_, _) =>
        {
            session.Stop();
            if (await ChooseTransitions(dialog, result, false)) dialog.Close(true);
        };
        var target = new Button { Content = "Target assistant…", IsVisible = !quick && !sort &&
            result.After.Options!.TargetSeconds > 0 && Math.Abs(b.Duration - result.After.Options.TargetSeconds) >= 0.05 };
        target.Click += async (_, _) =>
        {
            session.Stop();
            if (await ChooseTargetEdits(dialog, result)) dialog.Close(true);
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 7, Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                grid,
                new TextBlock { Text = $"Energy   ·   {EnergyName(goal)} goal (dashed) and estimated tune activity", IsVisible = goal != null },
                chart,
                new TextBlock { Text = difference.TrimStart(' ', '·'), IsVisible = difference != "", TextWrapping = TextWrapping.Wrap },
                list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { current, proposed, stop } },
                status, DialogButtons(dialog, "Cancel", target, choose, use)
            }
        } };
        return await dialog.ShowDialog<bool>(this);
    }
}
