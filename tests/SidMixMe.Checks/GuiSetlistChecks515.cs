using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;

internal static partial class GuiChecks
{
    private static void Setlists515(MixDocument doc, ListBox setlist)
    {
        int start = doc.History.Past;
        var ids = doc.Mix.Setlist.Select(c => c.Id).ToArray();
        _window.FindListed();
        var find = Dialog("Find in setlist");
        Activate(find, "Select matches");
        Check("search results become a setlist block", WaitFor(() => setlist.Selection.Count == 3, 5));
        Press("SetlistsButton");
        var manager = Dialog("Manage setlists");
        var lists = manager.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "ProjectSetlists");
        var name = manager.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SetlistName");
        name.Text = "Late night";
        Activate(manager, "New");
        Check("creating a named setlist parks the previous entries",
            doc.Mix.ActiveName == "Late night" && doc.Mix.Setlist.Count == 0 && doc.Mix.ParkedTunes.Count() == 3);
        lists.SelectedIndex = 1;
        Activate(manager, "Activate");
        Check("activation restores the original occurrence IDs", doc.Mix.Setlist.Select(c => c.Id).SequenceEqual(ids));
        Activate(manager, "Close");
        Wait(0.1);
        _window.FindListed();
        find = Dialog("Find in setlist");
        Activate(find, "Select matches");
        Wait(0.1);
        Press("SetlistsButton");
        manager = Dialog("Manage setlists");
        lists = manager.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "ProjectSetlists");
        lists.SelectedIndex = 1;
        Activate(manager, "Copy selection");
        Wait(0.1);
        Check("a copied block retains its order without sharing IDs",
            doc.Mix.ParkedTunes.Select(t => t.File).SequenceEqual(doc.Mix.Setlist.Select(t => t.File)) &&
            !doc.Mix.ParkedTunes.Any(c => ids.Contains(c.Id)));
        Check("all manager actions fit the compact dialog", manager.GetVisualDescendants().OfType<Button>()
            .Count(b => b.Content is "Activate" or "Copy selection" or "Move selection" or "Import…" or "Export…" && Inside(b, manager)) == 5);
        Picture("515-setlists", manager);
        Activate(manager, "Close");
        Wait(0.1);
        _window.FindListed();
        find = Dialog("Find in setlist");
        find.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "FindRepeated").IsChecked = true;
        var button = find.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Remove repeats…"));
        Check("duplicate removal is explicit", WaitFor(() => button.IsEnabled, 10));
        Activate(find, "Remove repeats…");
        Check("duplicate confirmation keeps the list intact until confirmed", doc.Mix.Setlist.Count == 3);
        if (button.Content is string title && title.StartsWith("Remove ", StringComparison.Ordinal))
            Activate(find, title);
        Check("verified duplicate removal preserves the first occurrence and parked copies",
            WaitFor(() => doc.Mix.Setlist.Count < 3, 10) && doc.Mix.Setlist.First().Id == ids[0] &&
            doc.Mix.ParkedTunes.Count() == 3);
        if (find.IsVisible) find.Close();
        doc.JumpHistory(start - doc.History.Past);
        Check("all setlist edits can be undone", doc.Mix.Setlist.Select(c => c.Id).SequenceEqual(ids) &&
            doc.Mix.OtherSetlists == null && doc.Mix.SetlistName == null);
        Wait(0.1);
    }
}
