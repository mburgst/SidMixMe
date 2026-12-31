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
        var total = new TextBlock { Name = "TimeResult", TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Accent) };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { Text = "Checking possible changes…", TextTrimming = TextTrimming.CharacterEllipsis };
        var before = new Button { Content = "A · Plan" };
        var after = new Button { Content = "B · Adjusted" };
        var stop = new Button { Content = "Stop" };
        var apply = new Button { Content = "Apply mix", Classes = { "accent" }, IsEnabled = false };
        session.Status = text => status.Text = text;
        var body = new StackPanel
        {
            IsVisible = false, Spacing = 9, Children =
            {
                list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { include, suggest, clear } },
                total, note,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { before, after, stop, compare.Controls } }
            }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                new TextBlock { Text = $"Plan   {TimelineView.Clock(plan.Proposed.Duration, true)}{TargetDifference(plan.Proposed.Duration, options)}", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Choose one change per tune. Selecting an alternative replaces any overlapping choice. Locks, manual edits and Must Play stay protected.", TextWrapping = TextWrapping.Wrap },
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
                status.Text = "No safe change brings this plan closer. Check tune limits or locks, or change the setlist.";
                return;
            }
            status.Text = "";
            body.IsVisible = true;
            HashSet<TargetEdit> chosen = [];
            Mix draft = plan.After;
            int index = 0;
            bool updating = false;
            TargetEdit Current() => edits.Choices[index];
            void Refresh(bool rebuild)
            {
                session.Stop();
                updating = true;
                var edit = Current();
                include.IsChecked = chosen.Contains(edit);
                if (rebuild)
                {
                    draft = chosen.Count == 0 ? plan.After : edits.Build(chosen);
                    double seconds = AutoMix.Duration(draft.Clips);
                    list.ItemsSource = edits.Choices.Select(e => (chosen.Contains(e) ? "✓  " : "") + e).ToArray();
                    list.SelectedIndex = index;
                    total.Text = $"{chosen.Count} {(chosen.Count == 1 ? "change" : "changes")}   ·   {TimelineView.Clock(seconds, true)}{TargetDifference(seconds, options)}";
                    apply.IsEnabled = after.IsEnabled = chosen.Count != 0;
                }
                note.Text = $"{edit.Name}   ·   {edit.Left.Title} at {TimelineView.Clock(edit.At, true)}" +
                    (edit.Right == null ? "" : $"   →   {edit.Right.Title}");
                updating = false;
            }
            void Suggest()
            {
                chosen.Clear();
                double error = edits.Duration - options.TargetSeconds;
                foreach (var edit in edits.Choices)
                    if (Math.Abs(error + edit.Delta) < Math.Abs(error) && !chosen.Any(edit.Overlaps))
                    {
                        chosen.Add(edit);
                        error += edit.Delta;
                    }
                Refresh(true);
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
                Refresh(false);
            };
            include.IsCheckedChanged += (_, _) =>
            {
                if (updating) return;
                chosen.RemoveWhere(Current().Overlaps);
                if (include.IsChecked == true) chosen.Add(Current());
                Refresh(true);
            };
            suggest.Click += (_, _) => Suggest();
            clear.Click += (_, _) => { chosen.Clear(); Refresh(true); };
            before.Click += (_, _) => compare.Play(false, Region(plan.After), Region(draft));
            after.Click += (_, _) => compare.Play(true, Region(plan.After), Region(draft));
            stop.Click += (_, _) => session.Stop();
            apply.Click += (_, _) => { plan.Timed = draft; dialog.Close(true); };
            Suggest();
        };
        return await dialog.ShowDialog<bool>(owner);
    }
}
