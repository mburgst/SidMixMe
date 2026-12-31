using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void VoiceRoleFeatures(MixDocument document)
    {
        document.Select(document.Mix.Clips[0]);
        Wait(0.1);
        string before = document.Snapshot;
        Press("RoleButton");
        var dialog = Dialog("Voice roles");
        ComboBox Pick(string name) => dialog.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == name);
        var section = Pick("RoleSection");
        Check("sections are available in the role editor", WaitFor(() => section.ItemCount > 1, 60));
        section.SelectedIndex = 1;
        var bass = Pick("RouteBass");
        bass.SelectedIndex = 3;
        section.SelectedIndex = 0;
        Check("role overrides apply to a single section", bass.SelectedIndex == 0);
        section.SelectedIndex = 1;
        Check("role editor remembers the override", bass.SelectedIndex == 3);
        Activate(dialog, "Reset section");
        Check("reset returns to the detected role", bass.SelectedIndex == 0);
        bass.SelectedIndex = 3;
        Pick("SoloRole").SelectedIndex = 1;
        Picture("511-voice-roles", dialog);
        if (!_setlist)
        {
            Activate(dialog, "Hear section");
            Check("audition the section before committing", WaitFor(() => document.Monitor.IsLooping, 15));
            Activate(dialog, "Stop");
        }
        Check("role preview leaves the project unchanged", document.Snapshot == before);
        Activate(dialog, "Apply");
        Check("apply the correction together with bass solo",
            document.Mix.Clips[0].RoleMap is { Solo: VoiceRole.Bass } updated &&
            updated.Regions[1].Number(VoiceRole.Bass) == 2);
        document.Undo();
        Check("one undo restores all voice roles", document.Snapshot == before);
    }

    private static void PlanFeatures(MixDocument document)
    {
        Window Proposal()
        {
            if (!WaitFor(() => _window.OwnedWindows.Any(w => w.Title?.StartsWith("Mix preview") == true), 120))
                throw new TimeoutException($"Proposal did not open. {Named<TextBlock>("StatusText").Text}");
            return Dialog("Mix preview");
        }
        var original = document.Mix.Options!;
        var target = Named<Button>("TargetButton", true);
        target.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var dialog = Dialog("Target time");
        Activate(dialog, "45 min");
        var minutes = dialog.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "TargetMinutes");
        Check("preset selects the advertised target", minutes.Text == "45:00");
        minutes.Text = "1:79";
        Activate(dialog, "Apply");
        Check("invalid seconds do not change the target", dialog.IsVisible && document.Options == original);
        minutes.Text = "1:16";
        Picture("40-time", dialog);
        Activate(dialog, "Apply");
        Named<CheckBox>("SmartBox", true).IsChecked = true;
        Check("target and smart transitions are stored on the project", document.Options is { TargetSeconds: 76, SmartTransitions: true });
        document.Select(document.Mix.Clips[0]);
        Wait(0.1);
        var selected = document.Selected!;
        double oldBeat = selected.FirstBeat;
        Press("GridButton");
        var grid = Dialog("Beat grid");
        var sections = grid.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "GridSections");
        Check("beat grid lists the detected sections with local tempo and voice roles",
            WaitFor(() => sections.IsVisible && sections.ItemCount > 2, 60) &&
            sections.Items[1] is string details && details.Contains("BPM") && details.Contains("Bass"));
        sections.SelectedIndex = 2;
        Activate(grid, "+10 ms");
        Activate(grid, "×2");
        if (!_setlist)
        {
            Activate(grid, "Loop");
            Check("audition the grid on a private plan", WaitFor(() => document.Player.IsLooping, 10));
        }
        Picture("41-grid", grid);
        Activate(grid, "Cancel");
        Check("closing beat preview discards the edited phase", selected.FirstBeat == oldBeat && WaitFor(() => !document.Player.IsLooping, 3));
        Press("GridButton");
        grid = Dialog("Beat grid");
        Activate(grid, "+10 ms");
        Activate(grid, "Apply");
        Check("the grid adjustment reaches the linked entry", selected.GridByHand &&
            Math.Abs(selected.FirstBeat - oldBeat - 0.01) < 1e-8 && document.Mix.Setlist[0].FirstBeat == selected.FirstBeat);
        Check("a shared beat edit leaves only the pending project choices",
            SetlistLinks.Of(document.Mix, Blend.Transitions(document.Mix)) is { OptionsChanged: true, Pending: 0 });
        document.Undo();
        Check("grid and linked entry restore with one undo", document.Mix.Clips[0].FirstBeat == oldBeat && !document.Mix.Clips[0].GridByHand);
        Check("undo also restores derived timeline analysis for smart transitions",
            WaitFor(() => document.Mix.Clips.All(c => c.Analysis is not null), 120));
        VoiceRoleFeatures(document);
        GuideFeatures(document);
        Check("the sort command becomes available", WaitFor(() => Named<Button>("SortButton").IsEnabled, 120));
        long revision = document.Revision;
        string order = string.Join(",", document.Mix.Setlist.Select(c => c.Id));
        Press("SortButton");
        var sort = Proposal();
        Check("an order proposal has not moved anything", revision == document.Revision && order == string.Join(",", document.Mix.Setlist.Select(c => c.Id)));
        Picture("42-order", sort);
        Activate(sort, "Cancel");
        Check("cancelling leaves the order intact", WaitFor(() => !Named<Button>("CancelButton").IsVisible, 5)
            && document.Revision == revision);
        Press("MakeMixButton");
        Activate(Dialog("Update the timeline"), "Update mix");
        var update = Proposal();
        if (!_setlist)
        {
            Activate(update, "Hear proposal");
            Check("a proposed transition plays with no edit", WaitFor(() => document.Player.IsLooping, 10) && document.Revision == revision);
        }
        Picture("43-update", update);
        Activate(update, "Apply");
        Check("the accepted proposal is a single undo step", WaitFor(() => document.Revision == revision + 1 &&
            !Named<Button>("CancelButton").IsVisible, 5));
        document.Undo();
        document.SetOptions(original);
    }
}
