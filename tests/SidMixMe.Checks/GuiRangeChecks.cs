using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void RangeFeatures(MixDocument document)
    {
        static T Field<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Window Open()
        {
            Key(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            return Dialog("Markers & range");
        }
        var timeline = Named<TimelineView>("Timeline");
        timeline.ZoomToFit();
        timeline.Focus();
        Wait(0.1);
        Drag(timeline, new Point(48, 12), new Point(176, 12), RawInputModifiers.Shift);
        Check("Shift-drag selects the ruler in timeline seconds", document.Mix.Range is { } drag &&
            Math.Abs(drag.From - timeline.ToSeconds(48)) < 0.1 && Math.Abs(drag.To - timeline.ToSeconds(176)) < 0.1);
        if (document.Mix.Range is null) return;
        var dialog = Open();
        Field<TextBox>(dialog, "MarkerName").Text = "Middle";
        Field<TextBox>(dialog, "MarkerAt").Text = "0:12.250";
        Field<ComboBox>(dialog, "MarkerColour").SelectedIndex = 5;
        Activate(dialog, "Add");
        Field<TextBox>(dialog, "RangeFrom").Text = "0:10";
        Field<TextBox>(dialog, "RangeTo").Text = "0:08";
        Activate(dialog, "Apply");
        Check("a reversed selection cannot be applied", dialog.IsVisible && document.Mix.Markers.Count == 0);
        Field<TextBox>(dialog, "RangeTo").Text = "0:20";
        Activate(dialog, "Apply");
        Check("time range and coloured marker are committed together", document.Mix.Range == new MixRange(10, 20)
            && document.Mix.Markers is [{ Name: "Middle", Colour: 5, At: 12.25 }]);
        dialog = Open();
        Picture("45-markers", dialog);
        Activate(dialog, "Clear range");
        Activate(dialog, "Cancel");
        Check("cancel keeps the selection and marker", document.Mix.Range == new MixRange(10, 20) && document.Mix.Markers.Count == 1);
        var task = _window.ChooseExport("Selection.wav");
        var export = Dialog("Audio export");
        var selection = Field<CheckBox>(export, "WriteRange");
        selection.IsChecked = true;
        Field<CheckBox>(export, "WriteTimes").IsChecked = true;
        var chapters = Field<CheckBox>(export, "UseMarkers");
        chapters.IsChecked = true;
        Check("range and marker export controls fit at 960 x 600", Inside(selection, export) && Inside(chapters, export)
            && !Field<CheckBox>(export, "WriteTracks").IsEnabled);
        Picture("46-selection", export);
        Activate(export, "Export");
        Check("range and marker chapters are opt-in", WaitFor(() => task.IsCompleted, 3) &&
            task.Result is { Range.From: 10, Range.To: 20, MarkerChapters: true, Separate: false });
        var reviewOptions = new SidMixMe.Files.AudioExportOptions();
        var review = _window.ReviewExport(_folder, reviewOptions);
        var blocked = Dialog("Check mix");
        Check("an existing folder cannot be accepted as audio output",
            WaitFor(() => Field<ListBox>(blocked, "ReviewLevels").ItemCount > 0, 10) &&
            !Field<Button>(blocked, "QueueReviewed").IsEnabled && !Field<CheckBox>(blocked, "AcceptWarnings").IsVisible);
        Activate(blocked, "Cancel");
        Check("cancelling preflight does not queue an export", WaitFor(() => review.IsCompleted, 3) && !review.Result);
        document.Edit(() => document.Mix.Markers.Add(new(12345, "Beyond end", 0)));
        review = _window.ReviewExport(Path.Combine(_folder, "checked.wav"), reviewOptions);
        var preflight = Dialog("Check mix");
        var accept = Field<CheckBox>(preflight, "AcceptWarnings");
        var queue = Field<Button>(preflight, "QueueReviewed");
        Check("preflight lets the user navigate to findings or accept deliberate choices",
            WaitFor(() => accept.IsEffectivelyVisible && Inside(accept, preflight), 10) &&
            Inside(queue, preflight) && !queue.IsEnabled && Field<Button>(preflight, "ReviewGoTo").IsEnabled);
        Picture("57-export-review", preflight);
        accept.IsChecked = true;
        Check("accepting warnings enables export without editing the timeline", queue.IsEnabled);
        Activate(preflight, "Queue export");
        Check("the acceptance applies to this export", WaitFor(() => review.IsCompleted, 3) && review.Result);
        document.Undo();
        if (!_setlist)
        {
            timeline.Focus();
            Key(PhysicalKey.L, RawInputModifiers.Control);
            Check("Ctrl+L loops a range without changing any clip loops", WaitFor(() => document.Player.IsLooping, 10));
            document.Player.Stop();
        }
        document.Undo();
        Check("one undo discards the marker and restores the ruler selection", document.Mix.Markers.Count == 0 && document.Mix.Range is not null);
        document.Undo();
        Check("one undo clears the drag", document.Mix.Range is null);
    }
}
