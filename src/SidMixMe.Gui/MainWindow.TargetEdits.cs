using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async Task<bool> ChooseTargetEdits(Window owner, MixProposal plan)
    {
        var dialog = PanelWindow("Target assistant", 650);
        using var session = new DraftLoop(_document);
        var compare = new PreviewSwitch(session);
        var options = plan.After.Options!;
        var list = new ComboBox { Name = "TimeEdit", HorizontalAlignment = HorizontalAlignment.Stretch };
        var include = new CheckBox { Content = "Include this change", Name = "TimeInclude" };
        var clear = new Button { Content = "Clear all" };
        var suggest = new Button { Content = "Suggest" };
        var priority = new ComboBox
        {
            Name = "TimePriority", Width = 185,
            ItemsSource = new[] { "Closest time", "Balanced · 0.5 s", "Musical fit · 2 s" }, SelectedIndex = 0
        };
        ToolTip.SetTip(priority, "Within the selected tolerance prefer fewer cuts and a smaller loss in transition quality.");
        var plans = new ComboBox { Name = "TimeSolutions", HorizontalAlignment = HorizontalAlignment.Stretch };
        var peak = new TextBox { Name = "PeakTime", Width = 84, PlaceholderText = "mm:ss" };
        var calm = new TextBox { Name = "CalmTime", Width = 84, PlaceholderText = "mm:ss" };
        ToolTip.SetTip(peak, "Optional entrance of the strongest measured tune. Press Suggest after editing.");
        ToolTip.SetTip(calm, "Optional entrance of the quietest subsequent tune. Press Suggest after editing.");
        var total = new TextBlock { Name = "TimeResult", TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Accent) };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { Text = "Checking possible changes…", TextTrimming = TextTrimming.CharacterEllipsis };
        var before = new Button { Content = "A · Plan" };
        var after = new Button { Content = "B · Adjusted" };
        var stop = new Button { Content = "Stop" };
        var apply = new Button { Content = owner == this ? "Apply mix" : "Use in draft", Classes = { "accent" }, IsEnabled = false };
        session.Status = text => status.Text = text;
        var body = new StackPanel
        {
            IsVisible = false, Spacing = 9, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                {
                    priority, new TextBlock { Text = "Peak", VerticalAlignment = VerticalAlignment.Center }, peak,
                    new TextBlock { Text = "Cool-down", VerticalAlignment = VerticalAlignment.Center }, calm, suggest
                }},
                plans, list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { include, clear } },
                total, note,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { before, after, stop, compare.Controls } }
            }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                new TextBlock { Text = $"Plan   {TimelineView.Clock(plan.Proposed.Duration, true)}{TargetDifference(plan.Proposed.Duration, options)}", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Choose a combination or edit one tune at a time. Optional times use measured energy. Lower cost favours intact phrases.", TextWrapping = TextWrapping.Wrap },
                body, status, DialogButtons(dialog, "Cancel", apply)
            }
        } };
        using var work = new CancellationTokenSource();
        dialog.Closed += (_, _) => work.Cancel();
        dialog.Opened += async (_, _) =>
        {
            var token = work.Token;
            TargetEdits edits;
            try { edits = await Task.Run(() => new TargetEdits(plan.After, plan.Before.Setlist, token), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e) { status.Text = e.Message; return; }
            if (token.IsCancellationRequested) return;
            if (edits.Choices.Count == 0)
            {
                status.TextWrapping = TextWrapping.Wrap;
                status.Text = "No safe adjustment is available. Check tune limits or locks, or change the setlist.";
                return;
            }
            status.Text = "";
            body.IsVisible = true;
            HashSet<TargetEdit> chosen = [];
            Mix draft = plan.After;
            int index = 0;
            bool updating = false;
            TargetEdit Current() => edits.Choices[index];
            CancellationTokenSource? active = null;
            void Refresh()
            {
                updating = true;
                var edit = Current();
                include.IsChecked = chosen.Contains(edit);
                note.Text = $"{edit.Name}   ·   {edit.Left.Title} at {TimelineView.Clock(edit.At, true)}" +
                    (edit.Right == null ? "" : $"   →   {edit.Right.Title}");
                updating = false;
            }
            void Publish()
            {
                session.Stop();
                updating = true;
                list.ItemsSource = edits.Choices.Select(e => (chosen.Contains(e) ? "✓  " : "") + e).ToArray();
                list.SelectedIndex = index;
                Refresh();
            }
            async void Rebuild(bool suggestBest = false, TimingOption? selected = null)
            {
                active?.Cancel();
                using var pending = active = CancellationTokenSource.CreateLinkedTokenSource(token);
                var cancel = pending.Token;
                var input = chosen.ToArray();
                var preference = (TimingPriority)Math.Max(0, priority.SelectedIndex);
                apply.IsEnabled = after.IsEnabled = false;
                total.Text = "Checking combinations…";
                double? Point(TextBox box)
                {
                    if (string.IsNullOrWhiteSpace(box.Text)) return null;
                    if (ReadTime(box, out double at) && at > 0 && at < options.TargetSeconds) return at;
                    throw new InvalidOperationException("Choose a time within the mix in seconds or minutes:seconds.");
                }
                try
                {
                    double? high = suggestBest ? Point(peak) : null, low = suggestBest ? Point(calm) : null;
                    if (low.HasValue && high.HasValue && low.Value <= high.Value) throw new InvalidOperationException("Cool-down must follow the peak.");
                    var answer = await Task.Run(() =>
                    {
                        var proposals = suggestBest ? edits.Suggestions(preference, high, low, cancel) : null;
                        var pick = selected ?? proposals?.FirstOrDefault();
                        TargetEdit[] picks = pick?.Changes ?? (suggestBest ? Array.Empty<TargetEdit>() : input);
                        var mix = picks.Length == 0 ? plan.After : edits.Build(picks, cancel);
                        cancel.ThrowIfCancellationRequested();
                        double seconds = AutoMix.Duration(mix.Clips);
                        return (mix, seconds, picks, proposals, pick);
                    }, cancel);
                    if (cancel.IsCancellationRequested) return;
                    draft = answer.mix;
                    double seconds = answer.seconds;
                    if (suggestBest)
                    {
                        updating = true;
                        plans.ItemsSource = answer.proposals;
                        plans.SelectedIndex = answer.pick == null ? -1 : 0;
                        plans.IsVisible = answer.pick != null;
                        updating = false;
                    }
                    if (suggestBest || selected != null)
                    {
                        chosen.Clear();
                        chosen.UnionWith(answer.picks);
                        if (chosen.Count > 0) index = edits.Choices.FindIndex(chosen.Contains);
                    }
                    Publish();
                    total.Text = (suggestBest && chosen.Count == 0 ? "No closer combination" :
                        $"{chosen.Count} {(chosen.Count == 1 ? "change" : "changes")}") +
                        $"   ·   {TimelineView.Clock(seconds, true)}{TargetDifference(seconds, options)}" +
                        (answer.pick?.Milestones is { Length: > 0 } labels ? "\n" + labels : "");
                    apply.IsEnabled = after.IsEnabled = chosen.Count != 0;
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                catch (InvalidOperationException ex) { if (!cancel.IsCancellationRequested) total.Text = ex.Message; }
                finally { if (active == pending) active = null; }
            }
            PreviewSwitch.Region Region(Mix mix)
            {
                var edit = Current();
                Clip c = mix.Clips.First(c => c.Id == edit.Left.Id);
                double point = MixDocument.PlaceOf(c, Math.Clamp(edit.At, c.In, c.Out));
                double start = Math.Max(c.Start, point - 6);
                return new(mix, start, Math.Min(AutoMix.Duration(mix.Clips), point + 10), c);
            }
            list.SelectionChanged += (_, _) =>
            {
                if (updating || list.SelectedIndex < 0) return;
                index = list.SelectedIndex;
                Refresh();
            };
            include.IsCheckedChanged += (_, _) =>
            {
                if (updating) return;
                Manual();
                chosen.RemoveWhere(Current().Overlaps);
                if (include.IsChecked == true) chosen.Add(Current());
                Rebuild();
            };
            plans.SelectionChanged += (_, _) =>
            {
                if (!updating && plans.SelectedItem is TimingOption option) Rebuild(selected: option);
            };
            priority.SelectionChanged += (_, _) => Rebuild(true);
            void Manual()
            {
                updating = true;
                plans.SelectedIndex = -1;
                updating = false;
            }
            peak.TextChanged += (_, _) => InvalidateGoals();
            calm.TextChanged += (_, _) => InvalidateGoals();
            void InvalidateGoals()
            {
                active?.Cancel();
                apply.IsEnabled = after.IsEnabled = plans.IsVisible = false;
                total.Text = "Press Suggest to plan with the new times.";
            }
            suggest.Click += (_, _) => Rebuild(true);
            clear.Click += (_, _) => { Manual(); chosen.Clear(); Publish(); Rebuild(); };
            before.Click += (_, _) => compare.Play(false, Region(plan.After), Region(draft));
            after.Click += (_, _) => compare.Play(true, Region(plan.After), Region(draft));
            stop.Click += (_, _) => session.Stop();
            apply.Click += (_, _) =>
            {
                if (!apply.IsEnabled || chosen.Count == 0) return;
                plan.Timed = draft;
                dialog.Close(true);
            };
            after.IsEnabled = false;
            Publish();
            Rebuild(true);
        };
        return await dialog.ShowDialog<bool>(owner);
    }
}
