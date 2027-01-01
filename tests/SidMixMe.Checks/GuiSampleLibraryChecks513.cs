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
        capture.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "SampleCollection").Text = "Machine";
        capture.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "SampleTags").Text = "kick, groove";
        Activate(capture, "Save sample");
        Check("saving a voice only creates a local bookmark", !capture.IsVisible && document.Snapshot == before);
        if (capture.IsVisible) { capture.Close(); return; }
        _window.ShowSamples();
        var library = Dialog("DJ sample library");
        var list = library.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "LibrarySamples");
        var rating = library.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "LibraryRating");
        var sort = library.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "LibrarySort");
        var collections = library.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "LibraryCollections");
        var search = library.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "SampleSearch");
        collections.SelectedIndex = 1;
        search.Text = "not-a-tag";
        Check("filter the sample collection by tag", WaitFor(() => list.ItemCount == 0, 3));
        search.Text = "groove";
        Check("the selected collection and tags find a matching voice", WaitFor(() => list.ItemCount == 1, 3)
            && Equals(collections.SelectedItem, "Machine"));
        sort.SelectedIndex = 5;
        Wait(0.2);
        var wave = library.GetVisualDescendants().OfType<SampleWave>().Single();
        Check("waveform, usage sorting, package and repair actions fit the compact library",
            Inside(wave, library) && Inside(sort, library) && sort.ItemCount == 6 &&
            library.GetVisualDescendants().OfType<Button>().Count(b => b.Content is "Import…" or "Export…" or "Repair…" && Inside(b, library)) == 3);
        rating.SelectedIndex = 5;
        Activate(library, "Update");
        Check("the sample rating survives a refresh outside project history",
            list.ItemCount == 1 && rating.SelectedIndex == 5 && before == document.Snapshot);
        Check("draw the selected voice after the rating refresh", WaitFor(() => wave.HasWave, 35));
        Wait(0.1);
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
