using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void SampleLibraryFeatures(MixDocument document, Clip sample)
    {
        string before = document.Snapshot;
        _window.CaptureSample(sample, sample.Start);
        var capture = Dialog("Save DJ sample");
        Activate(capture, "Save sample");
        Check("saving a voice only creates a local bookmark", !capture.IsVisible && document.Snapshot == before);
        if (capture.IsVisible) { capture.Close(); return; }
        _window.ShowSamples();
        var library = Dialog("DJ sample library");
        var list = library.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "LibrarySamples");
        var rating = library.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "LibraryRating");
        rating.SelectedIndex = 5;
        Activate(library, "Update");
        Check("the sample rating survives a refresh outside project history",
            list.ItemCount == 1 && rating.SelectedIndex == 5 && before == document.Snapshot);
        Picture("513-sample-library", library);
        if (!_setlist)
        {
            Activate(library, "Solo");
            Check("audition a saved SID voice without editing the timeline", WaitFor(() => document.Monitor.IsLooping, 15)
                && before == document.Snapshot);
            Activate(library, "Stop");
        }
        var timeline = Named<TimelineView>("Timeline");
        timeline.ZoomToFit();
        Wait(0.1);
        var previousDrag = _window.StartDrag;
        DataTransfer? carried = null;
        _window.StartDrag = (_, data) => { carried = data; return Task.CompletedTask; };
        try
        {
            var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
            Point grab = row.TranslatePoint(new Point(40, 8), library)!.Value;
            library.MouseMove(grab);
            library.MouseDown(grab, MouseButton.Left);
            library.MouseMove(grab + new Point(14, 0), RawInputModifiers.LeftMouseButton);
            library.MouseUp(grab, MouseButton.Left);
            Check("drag a saved sample from the library", carried != null);
            if (carried != null)
            {
                var over = timeline.TranslatePoint(new Point(timeline.ToX(2), 60), _window)!.Value;
                _window.DragDrop(over, RawDragEventType.DragEnter, carried, DragDropEffects.Copy);
                _window.DragDrop(over, RawDragEventType.DragOver, carried, DragDropEffects.Copy);
                _window.DragDrop(over, RawDragEventType.Drop, carried, DragDropEffects.Copy);
                Wait(0.1);
                Check("dropping a saved voice commits one new third-lane loop",
                    !library.IsVisible && document.Selected is { Lane: 2, Sample: not null } inserted &&
                    inserted.Id != sample.Id && inserted.Start == 2 && document.Snapshot != before);
                if (document.Snapshot != before) document.Undo();
                if (!library.IsVisible)
                {
                    _window.ShowSamples();
                    library = Dialog("DJ sample library");
                    list = library.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "LibrarySamples");
                }
            }
        }
        finally { _window.StartDrag = previousDrag; }
        Activate(library, "Remove");
        Check("removing a bookmark leaves its timeline clip intact", list.ItemCount == 0 && before == document.Snapshot);
        Activate(library, "Close");
    }
}
