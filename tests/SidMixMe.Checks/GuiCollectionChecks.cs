using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;

internal static partial class GuiChecks
{
    private static void TestCrates(ListBox list)
    {
        static T Part<T>(Window w, string name) where T : Control =>
            w.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        list.SelectedIndex = 0;
        var item = (TuneItem)list.SelectedItem!;
        list.Focus();
        Key(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        var dialog = Dialog("Collections");
        Part<TextBox>(dialog, "CrateName").Text = "Night";
        Activate(dialog, "Create");
        Part<ComboBox>(dialog, "CardRating").SelectedIndex = 4;
        Part<TextBox>(dialog, "CardTags").Text = "demo, party";
        Part<TextBox>(dialog, "CardNotes").Text = "Try near the end";
        Wait(0.1);
        Picture("59-collection", dialog);
        Check("collection controls fit the compact dialog", Inside(Part<TextBox>(dialog, "CardNotes"), dialog) &&
            dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Save song" or "Open").All(b => Inside(b, dialog)));
        Activate(dialog, "Open");
        Check("a manual crate contains the chosen song", WaitFor(() => list.ItemCount == 1 &&
            list.Items[0] is TuneItem tune && tune.File == item.File && tune.FixedSong > 0, 10));
        Press("FilterButton");
        var filters = Dialog("Tune filters");
        Part<TextBox>(filters, "FilterStars").Text = "4";
        Part<TextBox>(filters, "FilterTag").Text = "party";
        Part<TextBox>(filters, "SmartName").Text = "Party picks";
        Activate(filters, "Apply");
        var settings = Settings.Load();
        Check("a smart playlist retains the rating and tag across restarts",
            settings.Collections.Any(c => c is { Name: "Party picks", Rule.View: 0, Rule.Rating: 4, Rule.Tag: "party" }) &&
            settings.Cards[item.File].Any(c => c.Notes == "Try near the end") &&
            WaitFor(() => list.ItemCount > 0 && list.Items.OfType<TuneItem>().All(row => row.FixedSong > 0 &&
                SidMixMe.Mixing.MixFile.Md5Of(row.File) == SidMixMe.Mixing.MixFile.Md5Of(item.File)), 10));
        Press("FilterButton");
        Activate(Dialog("Tune filters"), "Reset");
        Check("two browser rows can be selected in the small window", WaitFor(() => list.ItemCount >= 2, 10));
        list.SelectedIndex = 0;
        list.Selection.Select(1);
        list.Focus();
        Key(PhysicalKey.B, RawInputModifiers.Control | RawInputModifiers.Shift);
        var batch = Dialog("Browse & mix");
        var scope = Part<ComboBox>(batch, "BrowseScope");
        Check("a multi-selection and both batch destinations fit at 960 x 600",
            scope.SelectedIndex == 0 && scope.SelectedItem as string == "Selected songs (2)" &&
            Inside(Part<Button>(batch, "BatchAdd"), batch) && Inside(Part<Button>(batch, "BatchMix"), batch));
        Part<ComboBox>(batch, "BatchRating").SelectedIndex = 6;
        Part<TextBox>(batch, "BatchTags").Text = "batch";
        Picture("510-browse", batch);
        Activate(batch, "Save details");
        Check("editing multiple songs preserves existing tags and notes", WaitFor(() => !batch.IsVisible, 10) &&
            Settings.Load().Cards[item.File].Any(c => c.Stars == 5 && c.Tags.Contains("batch") &&
                c.Tags.Contains("party") && c.Notes == "Try near the end"));
        list.Focus();
        Key(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        dialog = Dialog("Collections");
        Part<ComboBox>(dialog, "CrateList").SelectedIndex = 1;
        Activate(dialog, "Browse & mix…");
        batch = Dialog("Browse & mix");
        Check("a smart playlist targets every page for automatic mixing",
            Part<ComboBox>(batch, "BrowseScope").SelectedIndex == 1 && Part<Button>(batch, "BatchMix").IsEnabled);
        var document = Named<TimelineView>("Timeline").Document!;
        int before = document.Mix.Setlist.Count;
        Part<CheckBox>(batch, "SkipSongs").IsChecked = false;
        Part<TextBox>(batch, "SongLimit").Text = "1";
        Activate(batch, "To setlist");
        bool added = WaitFor(() => !batch.IsVisible && document.Mix.Setlist.Count == before + 1, 10);
        if (added) document.Undo();
        else if (batch.IsVisible) Activate(batch, "Cancel");
        Check("adding a limited smart playlist is one undoable setlist action", added && document.Mix.Setlist.Count == before);
        list.Focus();
        Key(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        Activate(Dialog("Collections"), "Library…");
        var library = Dialog("Personal library");
        Picture("510-library", library);
        Check("reconnect, export and merge are visible in the compact library",
            library.GetVisualDescendants().OfType<Button>().Count(b => b.Content is "Export…" or "Merge…" or "Reconnect files" &&
                Inside(b, library)) == 3);
        Activate(library, "Close");
        Press("FilterButton");
        Activate(Dialog("Tune filters"), "Reset");
        WaitFor(() => list.ItemCount >= 2, 10);
    }
}
