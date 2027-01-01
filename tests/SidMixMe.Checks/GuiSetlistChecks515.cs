using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;

internal static partial class GuiChecks
{
    private static void Setlists515(MixDocument doc, ListBox setlist)
    {
        // Background analysis may fill in BPM and key during a drag. Start
        // the byte-for-byte undo check from a fully analysed project.
        Check("the three occurrences have their final analysis before testing move history",
            WaitFor(() => doc.Mix.Setlist.Count == 3 && doc.Mix.Setlist.All(c => c.Analysis != null), 400));
        int start = doc.History.Past;
        var ids = doc.Mix.Setlist.Select(c => c.Id).ToArray();
        string snapshot = doc.Snapshot;
        _window.PreviewMove([ids[2]], 1);
        var move = Dialog("Preview move");
        var slots = move.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "MoveSlots");
        Button Action(string title) => move.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, title));
        Check("a middle insertion previews both neighbours without editing the timeline",
            WaitFor(() => Action("Move").IsEnabled, 35) && slots.ItemCount == 3 && slots.SelectedIndex == 1 &&
            Action("Hear entry").IsEnabled && Action("Hear exit").IsEnabled && doc.Snapshot == snapshot);
        Check("the insertion scores and controls stay inside the compact dialog",
            Inside(slots, move) && Inside(Action("Best position"), move) && Inside(Action("Cancel"), move));
        Picture("518-move", move);
        Activate(move, "Set A");
        slots.SelectedIndex = 0;
        Check("a second trial keeps both sides of A while slot B is being prepared",
            WaitFor(() => Action("Set B").IsEnabled, 35) && Action("A in").IsEnabled && Action("A out").IsEnabled);
        Activate(move, "Set B");
        Wait(0.1);
        Check("two positions show independent entry and exit controls with a single-step choice",
            !Action("B in").IsEnabled && Action("B out").IsEnabled && Inside(Action("Use A"), move) &&
            Inside(Action("Use B"), move) && Inside(Action("Move"), move) &&
            move.GetVisualDescendants().OfType<TextBlock>().Count(c => c.Text?.Contains(" BPM   ·   ") == true) >= 3 &&
            doc.Snapshot == snapshot);
        CheckPreview513(move);
        Picture("519-positions", move);
        Activate(move, "Use A");
        Wait(0.1);
        Check("apply moves the selected occurrence exactly once", doc.History.Past == start + 1 &&
            doc.Mix.Setlist.Select(c => c.Id).SequenceEqual([ids[0], ids[2], ids[1]]));
        doc.Undo();
        Check("a single undo restores the entire project before the move", doc.History.Past == start && doc.Snapshot == snapshot);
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
        int copied = doc.History.Past;
        Activate(manager, "Copy selection");
        Activate(manager, "Compare & merge…");
        Wait(0.15);
        var comparison = manager.OwnedWindows.Single(w => w.Title?.StartsWith("Compare setlists", StringComparison.Ordinal) == true);
        T Part<T>(string field) where T : Control => comparison.GetVisualDescendants().OfType<T>().Single(x => x.Name == field);
        var rows = Part<ListBox>("ListMatches");
        var merge = comparison.GetVisualDescendants().OfType<Button>().Single(x => Equals(x.Content, "Merge as new"));
        Check("the setlist comparison reports all six occurrences in a compact dialog",
            WaitFor(() => rows.ItemCount == 6, 15) && Inside(merge, comparison) && Inside(rows, comparison));
        Activate(comparison, "Choose fields…");
        Wait(0.1);
        var pick = comparison.OwnedWindows.Single(w => w.Title?.StartsWith("Fields from B", StringComparison.Ordinal) == true);
        var limits = pick.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "FromBTempoLimits");
        limits.IsChecked = true;
        Check("individual merge settings are reachable", Inside(limits, pick) && Inside(
            pick.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "FromBAll"), pick));
        Picture("517-fields", pick);
        Activate(pick, "Use choices");
        Wait(0.1);
        Part<ComboBox>("MergeOrder").SelectedIndex = 1;
        Check("merged setlist predicts runtime and fit before a single undoable commit",
            WaitFor(() => Part<TextBlock>("MergePreview").Text is { } text && text.Contains("mean fit") && text.Contains("Overrides 1"), 25));
        Picture("517-merge", comparison);
        Part<ComboBox>("ListFilter").SelectedIndex = 1;
        Wait(0.1);
        Check("comparison separates three missing occurrences", rows.ItemCount == 3);
        Part<TextBox>("MergedName").Text = "Both lists";
        Picture("516-compare-lists", comparison);
        Activate(comparison, "Merge as new");
        Check("merge creates a third list and preserves both originals", WaitFor(() => !comparison.IsVisible &&
            doc.Mix.ActiveName == "Both lists", 5) && doc.Mix.Setlist.Count == 6 &&
            doc.Mix.OtherSetlists?.Count == 2 && doc.Mix.ParkedTunes.Count() == 9);
        Activate(manager, "Close");
        Wait(0.1);
        doc.JumpHistory(copied - doc.History.Past);
        Check("undo restores the original two lists", doc.Mix.Setlist.Count == 3 && doc.Mix.ParkedTunes.Count() == 3);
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
