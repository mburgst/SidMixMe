using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void PlanningFeatures58(MixDocument document)
    {
        static T Part<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        string before = document.Snapshot;
        Named<Button>("EnergyButton", true).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var goal = Dialog("Energy goal");
        var preset = Part<ComboBox>(goal, "EnergyPreset");
        preset.SelectedIndex = 4;
        var middle = Part<Slider>(goal, "EnergyPoint2");
        middle.Value = 42;
        Wait(0.1);
        Check("the five energy points fit in a compact window and switch to Custom",
            preset.SelectedItem as string == "Custom" && Inside(Part<Slider>(goal, "EnergyPoint4"), goal));
        Picture("58-energy", goal);
        Activate(goal, "Apply");
        Check("the edited wave reaches Best order", document.Options.Energy == EnergyGoal.Wave with { Middle = 42 });
        Check("analysis completes before Best order", WaitFor(() => Named<Button>("SortButton").IsEnabled, 120));
        Press("SortButton");
        Check("the energy preview opens", WaitFor(() => _window.OwnedWindows.Any(w => w.Title?.StartsWith("Mix preview") == true), 120));
        var preview = Dialog("Mix preview");
        Check("estimated activity and the target curve fit below the proposal", Inside(Part<EnergyChart>(preview, "ProposedEnergy"), preview));
        Picture("58-order", preview);
        Activate(preview, "Cancel");
        WaitFor(() => !Named<Button>("CancelButton").IsVisible, 5);
        document.Undo();
        Check("dismissed proposals and undo leave the original project intact", before == document.Snapshot);

        var build = document.MakeMix((_, _) => { }, default);
        Check("build an automatic timeline for the replacement preview", WaitFor(() => build.IsCompletedSuccessfully, 180));
        Wait(0.1);
        string fresh = document.Snapshot;
        var entry = document.Mix.Setlist[1];
        _window.FindBridge(entry, replace: true, timeline: true);
        var dialog = Dialog("Replace tune");
        var list = Part<ListBox>(dialog, "BridgeList");
        var facts = Part<TextBlock>(dialog, "ReplacementFacts");
        Check("the replacement shows original and alternative energy, play time and total duration",
            WaitFor(() => list.ItemCount > 0 && facts.Text?.Contains("Mix") == true && Inside(facts, dialog), 180)
            && facts.Text!.Contains("Energy") && facts.Text.Contains("Plays") && document.Snapshot == fresh);
        Check("both adjacent ratings and both audition controls fit in the compact window",
            Inside(Part<TextBlock>(dialog, "BridgeIn"), dialog) && Inside(Part<TextBlock>(dialog, "BridgeOut"), dialog)
            && dialog.GetVisualDescendants().OfType<Button>().Where(b => b.Content is "Original in" or "New out" or "Replace")
                .Count(b => Inside(b, dialog)) == 3);
        if (!_setlist)
        {
            Activate(dialog, "Original in");
            Check("audition the original intro", WaitFor(() => document.Player.IsLooping, 30));
            Activate(dialog, "New out");
            Check("audition the replacement exit", WaitFor(() => document.Player.IsLooping, 30) && document.Snapshot == fresh);
        }
        Picture("58-replace", dialog);
        Activate(dialog, "Replace");
        Check("one action replaces the same linked slot in the timeline and setlist",
            document.Mix.Setlist[1].Id != entry.Id && document.Mix.Clips[1].SourceId == document.Mix.Setlist[1].Id);
        document.Undo();
        Check("one undo restores the entire original arrangement", fresh == document.Snapshot);
        document.Undo();
        Check("the replacement fixture leaves no project changes", before == document.Snapshot);
    }
}
