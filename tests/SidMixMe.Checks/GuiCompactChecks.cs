using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;

internal static partial class GuiChecks
{
    private static void CompactFeatures(MixDocument document)
    {
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.25);
        _window.ShowPlaybackEvents(_window);
        var journal = Dialog("Playback events");
        var history = journal.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "PlaybackGaps");
        Check("both output histories and navigation fit a 960 x 600 window", Inside(history, journal)
            && Inside(journal.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GapSeek"), journal));
        Picture("518-playback", journal);
        Activate(journal, "Close");
        var task = _window.ChooseExport("Test.wav");
        var export = Dialog("Audio export");
        var check = export.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CheckMix");
        Check("quality review and multi-format selection fit into 960 x 600",
            Inside(check, export) && export.GetVisualDescendants().OfType<CheckBox>().Where(b => b.Name?.StartsWith("Export") == true).Count(b => Inside(b, export)) == 3);
        Check("the optional report and recovery estimate fit into the compact export dialog",
            Inside(export.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "WriteReport"), export) &&
            Inside(export.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "ExportStorage"), export));
        var year = export.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "TagYear");
        year.Text = "oops";
        Activate(export, "Export");
        Check("bad metadata cannot start an export", export.IsVisible && !task.IsCompleted);
        year.Text = "1986";
        foreach (var box in export.GetVisualDescendants().OfType<CheckBox>()) box.IsChecked = true;
        Picture("31-export", export);
        Activate(export, "Export");
        Check("audio export collects tags, timestamps, CUE and edited tunes",
            WaitFor(() => task.IsCompleted, 3) && task.Result is { Cue: true, Separate: true, Tracklist: true, Report: true, Tags.Year: "1986", TargetLufs: -16 }
            && task.Result.Extensions(".wav").SequenceEqual([".wav", ".flac", ".mp3"]));

        Key(PhysicalKey.E, RawInputModifiers.Control | RawInputModifiers.Shift);
        var queue = Dialog("Export queue");
        Check("the queue opens with controls for additional exports and retries",
            Inside(queue.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "QueuedExports"), queue)
            && queue.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Add export…" && b.IsEnabled));
        var order = queue.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Name is "QueueFirst" or "QueueUp" or "QueueDown").ToArray();
        Check("priority and order controls fit at 960 x 600 and require a waiting job",
            order.Length == 3 && order.All(b => Inside(b, queue) && !b.IsEnabled));
        Picture("31-queue", queue);
        Activate(queue, "Close");

        Named<Button>("LibraryScanButton", true).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var scan = Dialog("Analyse library");
        var duty = scan.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "ScanDuty");
        Check("library scan controls fit into 960 x 600 and start at 25 percent",
            Inside(duty, scan) && duty.SelectedIndex == 1
            && Inside(scan.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Start scan"), scan));
        Picture("31-scan", scan);
        Activate(scan, "Close");

        var list = Named<ListBox>("TuneList");
        var search = Named<TextBox>("SearchBox");
        search.Text = "";
        Wait(0.4);
        Check("browser is available at 960 x 600", WaitFor(() => list.ItemCount > 0, 10));
        list.SelectedIndex = 0;
        list.ScrollIntoView(0);
        Wait(0.15);
        var item = (TuneItem)list.SelectedItem!;
        void RowButton(int column) => list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>()
            .First(b => b.DataContext is TuneItem && Grid.GetColumn(b) == column).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RowButton(0);
        Press("FilterButton");
        var filters = Dialog("Tune filters");
        filters.GetVisualDescendants().OfType<ComboBox>().Single().SelectedIndex = 1;
        Picture("32-filters", filters);
        Activate(filters, "Apply");
        Check("the star filters to the chosen tune", WaitFor(() => list.ItemCount == 1
            && list.Items[0] is TuneItem hit && hit.File == item.File && Named<Button>("FilterButton").Content as string == "Stars", 15));
        Wait(0.15);
        RowButton(4);
        var songs = Dialog("Choose a subtune");
        Picture("33-songs", songs);
        Activate(songs, "Use song");
        Check("the browser displays the chosen subtune", WaitFor(() => list.Items[0] is TuneItem { Song: > 0 }, 3));
        RowButton(0);
        Check("removing a favourite updates the results", WaitFor(() => list.ItemCount == 0, 5));
        Press("FilterButton");
        Activate(Dialog("Tune filters"), "Reset");
        Check("reset restores the library", WaitFor(() => list.ItemCount > 0, 10));
        TestCrates(list);

        document.Edit(() => document.Mix.Clips[0].Locked = true);
        Press("MakeMixButton");
        var update = Dialog("Update the timeline");
        Check("locks prevent a destructive rebuild", !update.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Rebuild all").IsEnabled);
        Picture("34-update", update);
        string before = document.Mix.ToJson();
        Activate(update, "Cancel");
        Wait(0.15);
        Check("cancel keeps the project untouched", document.Mix.ToJson() == before && !Named<Button>("CancelButton").IsVisible);
        document.Undo();
    }
}
