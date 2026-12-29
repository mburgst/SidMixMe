using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SidMixMe.Gui;

internal static partial class GuiChecks
{
    private static void CompactFeatures(MixDocument document)
    {
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.25);
        var task = _window.ChooseExport("Test.wav");
        var export = Dialog("Audio export");
        var year = export.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "TagYear");
        year.Text = "oops";
        Activate(export, "Export");
        Check("bad metadata cannot start an export", export.IsVisible && !task.IsCompleted);
        year.Text = "1986";
        foreach (var box in export.GetVisualDescendants().OfType<CheckBox>()) box.IsChecked = true;
        Picture("31-export", export);
        Activate(export, "Export");
        Check("audio export collects tags, timestamps, CUE and edited tunes",
            WaitFor(() => task.IsCompleted, 3) && task.Result is { Cue: true, Separate: true, Tracklist: true, Tags.Year: "1986" });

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
