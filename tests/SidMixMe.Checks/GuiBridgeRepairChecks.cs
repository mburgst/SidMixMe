using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void BridgeRepairFeatures(MixDocument document)
    {
        string fixture = Path.Combine(_folder, "tunes", "First_Beat.sid");
        if (!File.Exists(fixture)) return; // Real library runs supply their own files.
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.25);
        var list = Named<ListBox>("SetlistBox");
        list.SelectedIndex = 1;
        list.ScrollIntoView(1);
        Wait(0.15);
        list.ContainerFromIndex(1)!.Focus();
        string[] ids = [.. document.Mix.Setlist.Select(c => c.Id)];
        int timeline = document.Mix.Clips.Count;
        Key(PhysicalKey.F3);
        var dialog = Dialog("Find a bridge");
        var choices = dialog.GetVisualDescendants().OfType<CheckBox>().Where(c =>
            c.Name is "BridgeSubtunes" or "BridgeStars" or "BridgeSkip").ToList();
        Check("subtunes, favourites and repeat filters fit a compact bridge search",
            choices.Count == 3 && choices.All(c => Inside(c, dialog)));
        var candidates = dialog.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "BridgeList");
        Check("two transition ratings are available in the bridge finder", WaitFor(() => candidates.ItemCount > 0
            && dialog.GetVisualDescendants().OfType<TextBlock>().Count(c =>
                c.Name is "BridgeIn" or "BridgeOut" && c.Text?.Contains("/100") == true && Inside(c, dialog)) == 2, 180));
        var subtunes = choices.Single(c => c.Name == "BridgeSubtunes");
        if (WaitFor(() => subtunes.IsEnabled, 180))
        {
            subtunes.IsChecked = true;
            Check("changing subtune coverage refreshes the shortlist without touching the mix",
                WaitFor(() => subtunes.IsEnabled && candidates.ItemCount > 0, 180)
                && document.Mix.Clips.Count == timeline && ids.SequenceEqual(document.Mix.Setlist.Select(c => c.Id)));
        }
        if (!_setlist)
        {
            Activate(dialog, "Hear first");
            Check("audition the first handover", WaitFor(() => document.Player.IsLooping, 30));
            Activate(dialog, "Stop");
            Check("stop the private bridge preview", WaitFor(() => !document.Player.IsLooping, 5));
            Activate(dialog, "Hear second");
            Check("audition the second handover", WaitFor(() => document.Player.IsLooping, 30));
        }
        Picture("56-bridge", dialog);
        Activate(dialog, "Insert");
        Check("a bridge changes only the requested gap", document.Mix.Setlist.Count == ids.Length + 1
            && document.Mix.Setlist[2].Id == ids[1] && document.Mix.Clips.Count == timeline);
        document.Undo();
        Check("one undo removes the bridge", ids.SequenceEqual(document.Mix.Setlist.Select(c => c.Id)));
        PlanningFeatures58(document);

        string missing = Path.Combine(_folder, "moved.sid");
        string expected = MixFile.Md5Of(File.ReadAllBytes(fixture));
        string original = document.Mix.Setlist[0].File;
        document.Edit(() =>
        {
            document.Mix.Setlist[0].File = missing;
            document.Mix.Setlist[0].Md5 = expected;
        });
        Task repair = _window.RepairProject();
        Check("open the repair dialog", WaitFor(() => _window.OwnedWindows.Any(w => w.Title?.StartsWith("Repair project") == true), 10));
        var fix = Dialog("Repair project");
        var use = fix.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Apply");
        Check("the library finds a renamed SID without changing the mix", WaitFor(() => use.IsEnabled && Inside(use, fix), 10)
            && document.Mix.Setlist[0].File == missing);
        Picture("56-repair", fix);
        Activate(fix, "Apply");
        Check("repair installs a verified path", WaitFor(() => repair.IsCompletedSuccessfully, 10)
            && File.Exists(document.Mix.Setlist[0].File) && document.Mix.Setlist[0].Md5 == expected);
        document.Undo();
        Check("repair is one undo step", document.Mix.Setlist[0].File == missing);
        document.Undo();
        Check("project restored after repair test", document.Mix.Setlist[0].File == original);
    }
}
