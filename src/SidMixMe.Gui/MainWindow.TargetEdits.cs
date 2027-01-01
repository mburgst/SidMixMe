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
        var apply = new Button { Content = owner == this ? "Apply mix" : "Use in draft", Classes = { "accent" }, IsEnabled = false };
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
                new TextBlock { Text = "Suggest combines compatible changes and measures their total. Choose one change per tune. Locks, manual edits and Must Play stay protected.", TextWrapping = TextWrapping.Wrap },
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
            async void Rebuild(bool suggestBest = false)
            {
                active?.Cancel();
                using var pending = active = CancellationTokenSource.CreateLinkedTokenSource(token);
                var cancel = pending.Token;
                var input = chosen.ToArray();
                apply.IsEnabled = false;
                total.Text = "Checking combinations…";
                try
                {
                    var answer = await Task.Run(() =>
                    {
                        var picks = suggestBest ? edits.Suggest(cancel) : input;
                        var mix = picks.Length == 0 ? plan.After : edits.Build(picks, cancel);
                        cancel.ThrowIfCancellationRequested();
                        double seconds = AutoMix.Duration(mix.Clips);
                        return (mix, seconds, picks);
                    }, cancel);
                    if (cancel.IsCancellationRequested) return;
                    draft = answer.mix;
                    double seconds = answer.seconds;
                    if (suggestBest)
                    {
                        chosen.Clear();
                        // Measure the actual end, including any earlier, longer protected clip.
                        if (Math.Abs(seconds - options.TargetSeconds) < Math.Abs(edits.Duration - options.TargetSeconds))
                        {
                            chosen.UnionWith(answer.picks);
                            index = edits.Choices.FindIndex(chosen.Contains);
                        }
                        else
                        {
                            draft = plan.After;
                            seconds = edits.Duration;
                        }
                    }
                    Publish();
                    total.Text = (suggestBest && chosen.Count == 0 ? "No closer combination" :
                        $"{chosen.Count} {(chosen.Count == 1 ? "change" : "changes")}") +
                        $"   ·   {TimelineView.Clock(seconds, true)}{TargetDifference(seconds, options)}";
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
                chosen.RemoveWhere(Current().Overlaps);
                if (include.IsChecked == true) chosen.Add(Current());
                Rebuild();
            };
            suggest.Click += (_, _) => Rebuild(true);
            clear.Click += (_, _) => { chosen.Clear(); Publish(); Rebuild(); };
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
