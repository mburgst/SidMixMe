using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async Task<bool> TransferTransitions(Window owner, StudioDraft studio, Mix saved, VariantComparison differences)
    {
        var dialog = PanelWindow("Transfer transitions", 720);
        var source = studio.Mix;
        using var session = new DraftLoop(_document);
        var compare = new PreviewSwitch(session);
        var choices = StudioTransfer.Describe(source, saved, differences);
        var list = new ListBox
        {
            Name = "TransferRows", ItemsSource = choices, Height = 146,
            SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle
        };
        var all = new Button { Content = "All available" };
        var changed = new Button { Content = "Changed only" };
        var clear = new Button { Content = "Clear" };
        var summary = new TextBlock { Foreground = Brush.Parse(Colours.Accent), VerticalAlignment = VerticalAlignment.Center };
        var edge = new ComboBox { Name = "HearTransfer", HorizontalAlignment = HorizontalAlignment.Stretch };
        var status = new TextBlock { Name = "TransferStatus", TextTrimming = TextTrimming.CharacterEllipsis };
        var original = new Button { Content = "A · Draft" };
        var audition = new Button { Content = "B · Result" };
        var stop = new Button { Content = "Stop" };
        var use = new Button { Content = "Use selected", Classes = { "accent" } };
        static StackPanel Row(params Control[] controls)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var control in controls) line.Children.Add(control);
            return line;
        }
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                    "Click to include or remove each transition. A dot marks a change. " +
                    "Try the combined result before applying the recipes in one step." },
                list, Row(changed, all, clear, summary), edge, Row(original, audition, stop, compare.Controls),
                status, DialogButtons(dialog, "Cancel", use)
            }
        }};
        void Message(string text)
        {
            status.Text = text;
            ToolTip.SetTip(status, text);
        }
        session.Status = Message;
        CancellationTokenSource? active = null;
        bool selecting = false;
        StudioTransfer? plan = null;
        async void Prepare()
        {
            if (selecting) return;
            session.Stop();
            active?.Cancel();
            plan = null;
            original.IsEnabled = audition.IsEnabled = use.IsEnabled = false;
            var selected = list.SelectedItems?.OfType<TransferRow>().ToArray() ?? [];
            var ready = selected.Where(r => r.Edge != null).Select(r => r.Edge!).ToArray();
            summary.Text = $"{ready.Length} selected   ·   {choices.Count(c => c.Edge == null)} unavailable";
            string? last = (edge.SelectedItem as VariantEdge)?.To;
            edge.ItemsSource = ready;
            edge.SelectedIndex = ready.Length == 0 ? -1 : Math.Max(0, Array.FindIndex(ready, e => e.To == last));
            if (selected.FirstOrDefault(r => r.Conflict != null) is { } blocked)
            {
                Message($"Deselect this pair to continue. {blocked}");
                return;
            }
            if (ready.Length == 0) { Message("Choose one or more available transitions."); return; }
            Message("Checking the selected transitions together…");
            using var work = new CancellationTokenSource();
            active = work;
            var token = work.Token;
            try
            {
                // Debounce range selections. Never present an obsolete result to Apply.
                await Task.Delay(80, token);
                var preview = await Task.Run(() => StudioTransfer.Build(source, ready, token), token);
                if (token.IsCancellationRequested) return;
                plan = preview;
                double length = AutoMix.Duration(preview.Result.Clips);
                int lost = source.Clips.Count - preview.Result.Clips.Count;
                Message($"Result   ·   {TimelineView.Clock(length, true)}   ·   {length - studio.Summary.Duration:+0.0;-0.0;0} s" +
                    (lost > 0 ? $"   ·   {lost} automatic samples no longer fit" : "   ·   One draft undo restores all selected transitions."));
                original.IsEnabled = audition.IsEnabled = use.IsEnabled = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) Message(ex.Message); }
            finally { if (active == work) active = null; }
        }
        void Mark(Func<VariantEdge, bool> include)
        {
            selecting = true;
            try
            {
                list.Selection.Clear();
                for (int i = 0; i < choices.Length; i++)
                    if (choices[i].Edge is { } edit && include(edit)) list.Selection.Select(i);
            }
            finally { selecting = false; }
            Prepare();
        }
        void Hear(bool result)
        {
            if (plan == null || edge.SelectedItem is not VariantEdge edit) return;
            var row = new StudioRow(edit.Label, source.Clips.Find(c => c.Id == edit.To), plan.Result.Clips.Find(c => c.Id == edit.To));
            var (a, b) = row.Regions(source, plan.Result);
            compare.Play(result, a, b);
        }
        list.SelectionChanged += (_, _) => Prepare();
        changed.Click += (_, _) => Mark(e => e.Changed);
        all.Click += (_, _) => Mark(_ => true);
        clear.Click += (_, _) => Mark(_ => false);
        edge.SelectionChanged += (_, _) => session.Stop();
        original.Click += (_, _) => Hear(false);
        audition.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => session.Stop();
        use.Click += (_, _) =>
        {
            if (plan == null) return;
            try { studio.TakeTransitions(plan); dialog.Close(true); }
            catch (InvalidOperationException ex) { Message(ex.Message); }
        };
        dialog.Closed += (_, _) => active?.Cancel();
        Mark(e => e.Changed);
        return await dialog.ShowDialog<bool>(owner);
    }
}
