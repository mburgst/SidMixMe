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

    private void ChooseTarget()
    {
        OptionsButton.Flyout?.Hide();
        _ = PromptTarget(this, _document.Options.TargetSeconds);
    }

    private async Task<int?> PromptTarget(Window owner, int target)
    {
        var dialog = PanelWindow("Target time", 490);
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
            if (owner == this) _document.SetOptions(_document.Options with { TargetSeconds = seconds });
            dialog.Close(seconds);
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
        return await dialog.ShowDialog<int?>(owner);
    }

    internal async Task<bool> ReviewPlan(MixProposal result, bool update, bool quick = false)
    {
        bool sort = result.Order is not null;
        bool editable = !sort && !quick;
        var dialog = PanelWindow("Mix preview · Studio", 714);
        using var session = new DraftLoop(_document);
        var studio = new StudioDraft(result);
        var title = new TextBlock { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var grid = new Grid { ColumnDefinitions = new("1.5*,*,*"), RowSpacing = 3, ColumnSpacing = 10 };
        var goal = result.After.Options!.Energy;
        var chart = new EnergyChart { Name = "ProposedEnergy", Height = 38, IsVisible = goal != null };
        if (goal != null) ToolTip.SetTip(chart, $"Energy · {EnergyName(goal)} goal (dashed) and estimated tune activity");
        var duration = new TextBlock { Name = "StudioDuration", Foreground = Brush.Parse(Colours.Accent), TextWrapping = TextWrapping.Wrap };
        var overview = new StackPanel { Spacing = 5, Children = { title, grid, chart, duration } };

        void Overview()
        {
            grid.RowDefinitions.Clear();
            grid.Children.Clear();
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
            string modeName = sort ? "Best order   ·   Only the setlist will change" :
                studio.TimelineOnly ? "Timeline only   ·   Setlist changes stay pending" :
                update ? "Update mix   ·   Keep edits and locks" : result.Before.Clips.Count == 0 ? "Build mix" : "Rebuild all   ·   Replace the timeline";
            title.Text = modeName + (studio.CanUndo ? $"   ·   {studio.Last}" : "");
            var a = result.Current;
            var b = studio.Summary;
            Row(sort ? "Setlist estimates" : "Overview", "Current", "Draft");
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
            var options = studio.Mix.Options!;
            string difference = TargetDifference(b.Duration, options);
            if (options.TargetSeconds > 0 && b.Duration > options.TargetSeconds + 1 && studio.Mix.Clips.Any(c => c.HasHighlights))
                difference += "   ·   Over target with Must Play. Check other limits.";
            duration.Text = difference.TrimStart(' ', '·');
            duration.IsVisible = difference != "";
            if (goal != null) chart.Show(goal, studio.Mix.Clips);
        }

        static StackPanel Line(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            foreach (var item in controls) row.Children.Add(item);
            return row;
        }
        static ComboBox Picker(string name) => new() { Name = name, HorizontalAlignment = HorizontalAlignment.Stretch };
        var current = new Button { Content = "Hear current" };
        var proposed = new Button { Content = "Hear proposal" };
        var stop = new Button { Content = "Stop" };
        var use = new Button { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        var keepA = new Button { Content = "Keep A", IsVisible = false };
        var keepB = new Button { Content = "Keep B", IsVisible = false };
        var status = new TextBlock { Name = "DraftStatus", TextTrimming = TextTrimming.CharacterEllipsis };
        var changes = new TextBlock { Name = "DraftChanges", TextTrimming = TextTrimming.CharacterEllipsis };
        var compare = new PreviewSwitch(session);
        var blind = new CheckBox { Content = "Blind", Name = "DraftBlind" };
        var mode = Picker("DraftCompareBy");
        mode.ItemsSource = new[] { "Same tune", "Same time", "Same pair" };
        mode.SelectedIndex = 0;
        var list = Picker("DraftTune");
        var second = new TextBox { Name = "DraftPosition", Width = 90, PlaceholderText = "min:sec" };
        ToolTip.SetTip(second, "Go to a mix position in seconds or minutes:seconds");
        var go = new Button { Content = "Go" };
        var jump = Line(second, go);
        var selector = new Grid { ColumnDefinitions = new("147,*,Auto,80"), ColumnSpacing = 8, Children = { mode, list, jump, blind } };
        Grid.SetColumn(list, 1);
        Grid.SetColumn(jump, 2);
        Grid.SetColumn(blind, 3);
        var choose = new Button { Content = "Choose transitions…" };
        var target = new Button { Content = "Target assistant…" };
        var setTime = new Button { Content = "Set target…" };
        var undo = new Button { Content = "Undo draft", Name = "UndoDraft" };
        var redo = new Button { Content = "Redo draft", Name = "RedoDraft" };
        var files = new Button { Content = "Drafts…", Name = "StudioShelf" };
        files.IsVisible = undo.IsVisible = redo.IsVisible = editable;
        var recovery = new StudioRecovery { Failed = text => status.Text = text };
        var timeline = new Button { Content = "Use timeline", IsVisible = update && result.Before.Clips.Count != 0 };
        ToolTip.SetTip(timeline, "Start with the original timeline to optimise just a few pairs. Undo draft brings back the full proposal.");
        var edits = Line(choose, setTime, target, timeline);
        var samples = Picker("DraftSample");
        samples.Width = 272;
        var hear = new Button { Content = "Listen" };
        var change = new Button { Content = "Replace…" };
        var mute = new Button { Content = "Disable" };
        var sampleRow = Line(new TextBlock { Text = "DJ samples", VerticalAlignment = VerticalAlignment.Center }, samples, hear, change, mute);

        StudioRow[] rows = [];
        Clip[] layers = [];
        bool shuffled = false;
        bool hidden = false;
        StudioRow? Selected() => (uint)list.SelectedIndex < rows.Length ? rows[list.SelectedIndex] : null;
        Clip? Layer() => (uint)samples.SelectedIndex < layers.Length ? layers[samples.SelectedIndex] : null;
        void SampleControls()
        {
            var sample = Layer();
            mute.Content = sample?.Mute == true ? "Enable" : "Disable";
            hear.IsEnabled = sample != null;
            mute.IsEnabled = change.IsEnabled = sample != null && studio.Editable(sample);
            ToolTip.SetTip(change, change.IsEnabled ? "Replace this voice in the draft" : "The sample or its host is protected");
        }
        void Details()
        {
            var row = Selected();
            changes.Text = row?.Changes(result.Before, studio.Mix) ?? "No transitions to compare.";
            if (row?.Seconds is { } at) second.Text = RangeTime(at);
            ToolTip.SetTip(changes, changes.Text);
            current.IsEnabled = row?.Current != null;
            proposed.IsEnabled = row?.Draft != null;
            blind.IsEnabled = current.IsEnabled && proposed.IsEnabled;
        }
        void Rows(double? position = null)
        {
            session.Stop();
            var previous = Selected();
            var by = (CompareBy)Math.Max(0, mode.SelectedIndex);
            jump.IsVisible = by == CompareBy.Position;
            if (jump.IsVisible) position ??= previous?.Seconds ?? previous?.Draft?.Start ?? previous?.Current?.Start;
            rows = StudioComparison.Rows(result.Before, studio.Mix, by, position);
            int start = by == CompareBy.Occurrence && rows.Length > 1 ? 1 : 0;
            int match = position != null ? Array.FindIndex(rows, r => r.Seconds == position) :
                previous == null ? -1 : Array.FindIndex(rows, r =>
                    r.Draft?.Id == previous.Draft?.Id && r.Current?.Id == previous.Current?.Id);
            if (match < 0) match = Array.FindIndex(rows, start, r => r.Current != null && r.Draft != null);
            list.ItemsSource = rows.Select(r => r.Label).ToArray();
            list.SelectedIndex = rows.Length == 0 ? -1 : match >= 0 ? match : start;
            Details();
        }
        void Refresh()
        {
            Overview();
            Rows();
            int previous = samples.SelectedIndex;
            layers = [.. studio.Mix.Clips.Where(c => c.Sample != null).OrderBy(c => c.Start)];
            samples.ItemsSource = layers.Select(c => $"{TimelineView.Clock(c.Start, true)}   ·   {(c.Mute ? "Off   ·   " : "")}{c.Title}").ToArray();
            samples.SelectedIndex = layers.Length == 0 ? -1 : Math.Clamp(previous, 0, layers.Length - 1);
            sampleRow.IsVisible = editable && layers.Length > 0;
            edits.IsVisible = editable;
            choose.IsEnabled = studio.Mix.Decks.Skip(1).Any();
            timeline.IsEnabled = !studio.TimelineOnly;
            undo.IsEnabled = studio.CanUndo;
            redo.IsEnabled = studio.CanRedo;
            if (editable && (studio.CanUndo || studio.CanRedo)) recovery.Capture(studio.Mix);
            target.IsEnabled = studio.Mix.Options!.TargetSeconds > 0;
            ToolTip.SetTip(target, "Set a target first. Even on time, optional energy goals can improve the placement of a peak or cool-down.");
            SampleControls();
        }

        session.Status = text => status.Text = !hidden || text.Length == 0 ? text :
            session.Active ? "Blind comparison" : "Preview unavailable. Uncheck Blind for details.";
        mode.SelectionChanged += (_, _) => Rows();
        void Go()
        {
            if (ReadTime(second, out double at) && at < Math.Max(result.Current.Duration, studio.Summary.Duration))
                Rows(at);
            else status.Text = "Choose a position within the mix in seconds or minutes:seconds.";
        }
        go.Click += (_, _) => Go();
        second.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            Go();
        };
        list.SelectionChanged += (_, _) => { session.Stop(); Details(); };
        samples.SelectionChanged += (_, _) => { session.Stop(); SampleControls(); };
        void Hear(bool b)
        {
            if (Selected() is not { } row) return;
            var (left, right) = row.Regions(result.Before, studio.Mix);
            compare.Play(b, shuffled ? right : left, shuffled ? left : right);
        }
        current.Click += (_, _) => Hear(false);
        proposed.Click += (_, _) => Hear(true);
        blind.IsCheckedChanged += (_, _) =>
        {
            session.Stop();
            hidden = blind.IsChecked == true;
            shuffled = hidden && Random.Shared.Next(2) != 0;
            overview.IsVisible = changes.IsVisible = use.IsVisible = !hidden;
            edits.IsVisible = editable && !hidden;
            files.IsVisible = undo.IsVisible = redo.IsVisible = editable && !hidden;
            sampleRow.IsVisible = editable && layers.Length > 0 && !hidden;
            mode.IsEnabled = list.IsVisible = !hidden;
            jump.IsVisible = !hidden && mode.SelectedIndex == (int)CompareBy.Position;
            current.Content = hidden ? "Hear A" : "Hear current";
            proposed.Content = hidden ? "Hear B" : "Hear proposal";
            keepA.IsVisible = keepB.IsVisible = hidden;
            status.Text = hidden ? "Random A/B. Keep either version or uncheck Blind to return to the draft." : "";
        };
        stop.Click += (_, _) => session.Stop();
        void Accept(bool draft)
        {
            if (draft) studio.Accept();
            dialog.Close(draft);
        }
        keepA.Click += (_, _) => Accept(shuffled);
        keepB.Click += (_, _) => Accept(!shuffled);
        use.Click += (_, _) => { if (!hidden) Accept(true); };
        undo.Click += (_, _) => { studio.Undo(); Refresh(); };
        redo.Click += (_, _) => { studio.Redo(); Refresh(); };
        files.Click += async (_, _) =>
        {
            session.Stop();
            if (await BrowseDrafts(dialog, studio)) Refresh();
        };
        timeline.Click += (_, _) => { studio.UseTimeline(); Refresh(); };
        choose.Click += async (_, _) =>
        {
            session.Stop();
            var child = studio.Child();
            if (await ChooseTransitions(dialog, child, false) && child.Accepted is { } selection)
            {
                studio.Update(selection.Draft, "Transitions");
                Refresh();
            }
        };
        setTime.Click += async (_, _) =>
        {
            session.Stop();
            int old = studio.Mix.Options!.TargetSeconds;
            if (await PromptTarget(dialog, old) is int seconds && seconds != old)
            {
                studio.SetTarget(seconds);
                Refresh();
            }
        };
        target.Click += async (_, _) =>
        {
            session.Stop();
            var child = studio.Child();
            if (await ChooseTargetEdits(dialog, child) && child.Timed is { } adjusted)
            {
                studio.Update(adjusted, "Timing");
                Refresh();
            }
        };
        hear.Click += (_, _) =>
        {
            if (Layer() is { } c) session.Start(studio.Mix, c.Start - 2, MixPlan.EndOf(c) + 2);
        };
        mute.Click += (_, _) =>
        {
            if (Layer() is not { } c) return;
            studio.ChangeSample(c, null);
            Refresh();
        };
        change.Click += async (_, _) =>
        {
            session.Stop();
            if (Layer() is { } c && await ChooseDjSample(dialog, studio.Mix, c) is { } next)
            {
                studio.ChangeSample(c, next);
                Refresh();
            }
        };

        Refresh();
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 7, Children =
            {
                overview, edits, sampleRow, selector, changes,
                Line(current, proposed, stop, compare.Controls),
                status, DialogButtons(dialog, "Cancel", files, undo, redo, keepA, keepB, use)
            }
        } };
        try { return await dialog.ShowDialog<bool>(this); }
        finally { await recovery.Finish(clean: !_closing); }
    }
}
