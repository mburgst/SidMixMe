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
        var timeline = Named<TimelineView>("Timeline");
        var clip = document.Mix.Clips[0];
        timeline.SetMode(EditMode.Move);
        timeline.ZoomToFit();
        double source = clip.RoleMap!.Regions[1].From;
        timeline.Zoom(12 / timeline.Scale, 0);
        timeline.Reveal(clip);
        Check("the corrected bass is labelled on oscillator 2",
            WaitFor(() => timeline.RoleArea(clip, 1, source) != null, 3));
        if (timeline.RoleArea(clip, 1, source) is { } area)
        {
            Picture("512-timeline-roles");
            Click(timeline, area.Center);
            dialog = Dialog("Voice roles");
            Check("the role label opens the matching source section", Pick("RoleSection").SelectedIndex == 1
                && Pick("RouteBass").SelectedIndex == 3);
            Activate(dialog, "Cancel");
        }
        timeline.ZoomToFit();
        document.Undo();
        Check("one undo restores all voice roles", document.Snapshot == before);
    }

    private static void DjSampleFeatures(MixDocument document)
    {
        string previous = document.Snapshot;
        var pulses = document.Mix.Setlist.DistinctBy(c => c.File).ToArray();
        var fixture = DjEditorChecks512.Fixture(pulses[0], pulses[1]);
        document.Edit(() => document.Mix.Clips = fixture.Clips);
        var sample = fixture.Clips.First(c => c.Sample != null);
        var otherSlots = fixture.Clips.Where(c => c.Id != sample.Id).ToArray();
        Navigator514(document, sample);
        document.Select(sample);
        string before = document.Snapshot;
        _window.EditDjSample(sample);
        var dialog = Dialog("Edit DJ sample");
        CheckPreview513(dialog);
        ComboBox Pick(string name) => dialog.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == name);
        var candidates = dialog.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "SampleAlternatives");
        Pick("SampleSource").SelectedIndex = 1;
        Pick("SampleVoice").SelectedIndex = 1;
        Pick("SampleBars").SelectedIndex = 0;
        Pick("SamplePlays").SelectedIndex = 2;
        Check("filtering alternatives leaves other DJ samples untouched", candidates.ItemCount > 1 && before == document.Snapshot);
        Activate(dialog, "Regenerate");
        Check("regenerate finds another downbeat for the same slot", candidates.SelectedIndex == 1);
        Picture("512-dj-sample", dialog);
        if (!_setlist)
        {
            Activate(dialog, "A · Original");
            Check("audition the original sample in context", WaitFor(() => document.Monitor.IsLooping, 15));
            Activate(dialog, "B · Alternative");
            Wait(0.3);
            Check("B keeps playing on a private plan", document.Monitor.IsLooping && before == document.Snapshot);
            Activate(dialog, "Stop");
        }
        Activate(dialog, "Replace sample");
        Check("one replacement preserves the sample identity and other slots",
            document.Selected is { } changed && changed.Id == sample.Id && DjMix.SampleInfo(changed) == (1, 1, 4)
            && document.Mix.Clips.Where(c => c.Id != sample.Id).SequenceEqual(otherSlots));
        SampleLibraryFeatures(document, document.Mix.Clips.Single(c => c.Id == sample.Id));
        document.Undo();
        Check("undo restores the original DJ sample", before == document.Snapshot);
        document.Undo();
        Check("the sample fixture leaves the project intact", previous == document.Snapshot);
        document.Select(document.Mix.Clips[0]);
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
        DjSampleFeatures(document);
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
