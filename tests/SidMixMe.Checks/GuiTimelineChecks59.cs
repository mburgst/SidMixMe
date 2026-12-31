using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void TimelineFeatures59(TimelineView timeline, MixDocument document)
    {
        string before = document.Snapshot;
        var size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.2);
        timeline.Focus();
        Key(PhysicalKey.Digit1);
        timeline.ZoomToFit();
        timeline.OffsetY = 0;
        var order = document.Mix.Clips.OrderBy(c => c.Start).ToList();
        var a = At(timeline, order[0], 0.55, 9);
        var b = At(timeline, order[1], 0.55, 9);
        var c = At(timeline, order[^1], 0.55, 9);
        Click(timeline, a);
        Drag(timeline, c, c, RawInputModifiers.Shift);
        Check("Shift-click selects a range in playback order", document.SelectionCount == order.Count);
        Drag(timeline, b, b, RawInputModifiers.Control);
        Check("Ctrl-click toggles an occurrence", document.SelectionCount == order.Count - 1 && !document.IsSelected(order[1]));
        Key(PhysicalKey.Escape);
        Check("Esc keeps just the active tune", document.SelectionCount == 1);
        Drag(timeline, new Point(timeline.Bounds.Width - 12, TimelineView.RulerHeight + 1), new Point(35, b.Y + 6));
        Check("a selection rectangle crosses both decks", document.SelectionCount == order.Count);
        Picture("59-selection");
        Drag(timeline, a, a + new Point(20, 0), RawInputModifiers.Shift);
        Check("a group drag shifts all starts together", order[0].Start > 0 &&
            Math.Abs((At(timeline, order[1], 0.55, 9).X - b.X) - 20) < 1);
        document.Undo();
        Check("one undo restores the entire move", before == document.Snapshot);
        Key(PhysicalKey.A, RawInputModifiers.Control);
        Key(PhysicalKey.D, RawInputModifiers.Control);
        Check("Ctrl+D duplicates the selected block in one edit", document.Mix.Clips.Count == order.Count * 2 &&
            document.SelectionCount == order.Count && !document.Selection.Any(order.Contains));
        document.Undo();
        var clip = document.Mix.Clips[0];
        document.Select(clip);
        timeline.Focus();
        Key(PhysicalKey.L, RawInputModifiers.Shift);
        var dialog = Dialog("Loop assistant");
        var list = dialog.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "LoopSuggestions");
        Check("loop fit and controls are visible on the compact screen",
            WaitFor(() => list.SelectedItem is LoopSuggestion, 30) && Inside(list, dialog) &&
            dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Apply" or "Hear seam" or "Cancel")
                .Count(b => Inside(b, dialog)) == 3);
        var fade = dialog.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == "LoopFade");
        fade.SelectedIndex = 4;
        var refine = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Refine PCM");
        Activate(dialog, "Refine PCM");
        Check("sample refinement returns a private seam score and keeps the controls visible",
            WaitFor(() => refine.IsEnabled && dialog.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.StartsWith("PCM shift") == true), 30) && Inside(fade, dialog) &&
            Inside(refine, dialog) && document.Snapshot == before);
        Picture("59-loop", dialog);
        if (!_setlist)
        {
            Activate(dialog, "Hear seam");
            Check("the loop seam is auditioned privately", WaitFor(() => document.Monitor.IsLooping, 30) && document.Snapshot == before);
        }
        Activate(dialog, "Apply");
        Check("the loop assistant inserts the selected passage and fade", clip.Loop is { Times: 2, CrossfadeMs: 5 });
        document.Undo();
        Check("one undo after a loop restores the entire arrangement", before == document.Snapshot);
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.2);
    }
}
