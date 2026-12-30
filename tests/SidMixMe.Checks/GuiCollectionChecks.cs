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
            WaitFor(() => list.ItemCount == 1 && list.Items[0] is TuneItem { FixedSong: > 0 }, 10));
        Press("FilterButton");
        Activate(Dialog("Tune filters"), "Reset");
        WaitFor(() => list.ItemCount > 0, 10);
    }
}
