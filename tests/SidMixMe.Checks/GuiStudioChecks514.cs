using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void Studio514(MixDocument document)
    {
        Size size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.15);
        var original = document.Snapshot;
        var source = PlanningChecks512.TimeProposal();
        var before = source.After.WorkingCopy();
        before.Setlist = source.Before.Setlist;
        var plan = source with { Before = before, Current = source.Proposed };
        var task = _window.ReviewPlan(plan, true);
        var dialog = Dialog("Mix preview");
        Window Child(string title)
        {
            if (!WaitFor(() => dialog.OwnedWindows.Any(w => w.Title?.StartsWith(title, StringComparison.Ordinal) == true), 15))
                throw new TimeoutException($"Studio did not open {title}.");
            Wait(0.15);
            return dialog.OwnedWindows.Single(w => w.Title?.StartsWith(title, StringComparison.Ordinal) == true);
        }
        static T Field<T>(Window w, string name) where T : Control =>
            w.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        static Button ButtonIn(Window w, string label) =>
            w.GetVisualDescendants().OfType<Button>().Single(c => Equals(c.Content, label));
        CheckPreview513(dialog);
        var mode = Field<ComboBox>(dialog, "DraftCompareBy");
        var tune = Field<ComboBox>(dialog, "DraftTune");
        mode.SelectedIndex = 2;
        Check("all three handovers can be compared", tune.ItemCount == 3);
        mode.SelectedIndex = 1;
        Field<TextBox>(dialog, "DraftPosition").Text = "1:03.5";
        Activate(dialog, "Go");
        Check("A/B can start at any mix time between handovers",
            tune.ItemCount == 5 && Field<TextBlock>(dialog, "DraftChanges").Text?.Contains("Same mix position") == true);
        var blind = Field<CheckBox>(dialog, "DraftBlind");
        blind.IsChecked = true;
        Wait(0.1);
        Check("blind comparison hides both the tune and changes and offers two unbiased choices",
            !tune.IsEffectivelyVisible && !Field<TextBlock>(dialog, "DraftChanges").IsEffectivelyVisible &&
            Inside(ButtonIn(dialog, "Keep A"), dialog) && Inside(ButtonIn(dialog, "Keep B"), dialog));
        blind.IsChecked = false;
        Activate(dialog, "Choose transitions…");
        var pairs = Child("Choose transitions");
        Activate(pairs, "None");
        Field<CheckBox>(pairs, "ProtectPair").IsChecked = true;
        Check("a protected pair is ready to merge", WaitFor(() => ButtonIn(pairs, "Use in draft").IsEnabled, 10));
        Activate(pairs, "Use in draft");
        Check("a nested edit stays in the studio", WaitFor(() => ButtonIn(dialog, "Undo draft").IsEnabled, 10)
            && document.Snapshot == original && !task.IsCompleted);
        Activate(dialog, "Undo draft");
        Check("redo stays available in the compact Studio", ButtonIn(dialog, "Redo draft").IsEnabled &&
            Inside(ButtonIn(dialog, "Redo draft"), dialog) && Inside(ButtonIn(dialog, "Drafts…"), dialog));
        Activate(dialog, "Redo draft");
        Check("redo reinstates the lock without touching the project", ButtonIn(dialog, "Undo draft").IsEnabled &&
            !ButtonIn(dialog, "Redo draft").IsEnabled && document.Snapshot == original);
        var key = "Review-" + Guid.NewGuid().ToString("N");
        try
        {
            Activate(dialog, "Drafts…");
            var files = Child("Studio drafts");
            Field<TextBox>(files, "StudioName").Text = key;
            Activate(files, "Save new");
            Check("save a named draft with selectable pairs and compact controls", WaitFor(() =>
                ButtonIn(files, "Resume draft").IsEnabled && Field<ComboBox>(files, "StudioPairs").ItemCount == 3, 10)
                && Inside(ButtonIn(files, "Use transition"), files) && Inside(ButtonIn(files, "Resume draft"), files));
            Picture("515-drafts", files);
            Window Transfers()
            {
                Activate(files, "Select transitions…");
                Wait(0.15);
                return files.OwnedWindows.Single(w => w.Title?.StartsWith("Transfer transitions", StringComparison.Ordinal) == true);
            }
            var transfer = Transfers();
            var options = Field<ListBox>(transfer, "TransferRows");
            Check("the studio identifies both conflicts around a locked first handover before applying",
                options.Items.OfType<TransferRow>().Count(r => r.Conflict == "Locked in current draft") == 2 &&
                Inside(ButtonIn(transfer, "Use selected"), transfer));
            Activate(transfer, "Cancel");
            Wait(0.1);
            Activate(files, "Cancel");
            Wait(0.1);
            Activate(dialog, "Undo draft");
            Activate(dialog, "Drafts…");
            files = Child("Studio drafts");
            Check("saved draft survives closing and reopening the shelf", WaitFor(() =>
                Equals(Field<ComboBox>(files, "StudioFiles").SelectedItem, key) && ButtonIn(files, "Resume draft").IsEnabled, 10));
            transfer = Transfers();
            Activate(transfer, "All available");
            Check("all three handovers can be selected and auditioned together at 960 x 600",
                WaitFor(() => ButtonIn(transfer, "Use selected").IsEnabled, 10) &&
                Field<ComboBox>(transfer, "HearTransfer").ItemCount == 3 &&
                Inside(ButtonIn(transfer, "B · Result"), transfer) && document.Snapshot == original);
            Picture("516-transfer", transfer);
            Activate(transfer, "Use selected");
            Check("the group transfers to the studio as one edit", WaitFor(() =>
                !files.IsVisible && ButtonIn(dialog, "Undo draft").IsEnabled, 5) && document.Snapshot == original);
            Activate(dialog, "Undo draft");
            Check("one draft undo restores the state before all three transfers", !ButtonIn(dialog, "Undo draft").IsEnabled);
            Activate(dialog, "Drafts…");
            files = Child("Studio drafts");
            Check("the saved draft remains available after transferring its recipes",
                WaitFor(() => ButtonIn(files, "Resume draft").IsEnabled, 10));
            Activate(files, "Resume draft");
            Check("resume restores only the private snapshot", WaitFor(() =>
                ButtonIn(dialog, "Undo draft").IsEnabled && !files.IsVisible, 5) && document.Snapshot == original);
        }
        finally { StudioStorage.Delete(key); }
        Activate(dialog, "Target assistant…");
        var target = Child("Target assistant");
        Check("time adjustment stays available after locking a pair",
            WaitFor(() => ButtonIn(target, "Use in draft").IsEnabled, 10));
        var priorities = Field<ComboBox>(target, "TimePriority");
        var solutions = Field<ComboBox>(target, "TimeSolutions");
        Check("timing strategies, optional energy targets and candidate list fit at 960 x 600",
            priorities.ItemCount == 3 && solutions.ItemCount > 0 && Inside(solutions, target) &&
            Inside(Field<TextBox>(target, "CalmTime"), target) && Inside(ButtonIn(target, "Use in draft"), target));
        priorities.SelectedIndex = 1;
        Check("the balanced suggestion can be inspected before applying",
            WaitFor(() => ButtonIn(target, "Use in draft").IsEnabled, 10));
        Picture("515-time", target);
        Activate(target, "Use in draft");
        Check("the studio displays the new duration",
            WaitFor(() => Field<TextBlock>(dialog, "StudioDuration").Text?.Contains("on target") == true, 10));
        Wait(0.1);
        Picture("514-studio", dialog);
        Activate(dialog, "Apply");
        Check("Apply hands off one draft with both edits and leaves the document for its caller",
            WaitFor(() => task.IsCompleted, 5) && task.Result && plan.StudioDraft is { } final &&
            final.Clips[1].LockTransition && AutoMix.Duration(final.Clips) == plan.After.Options!.TargetSeconds &&
            document.Snapshot == original);
        var dj = DjEditorChecks512.Fixture();
        var second = MixProposal.ForSelection(dj, dj.Options!);
        task = _window.ReviewPlan(second, true);
        dialog = Dialog("Mix preview");
        Activate(dialog, "Replace…");
        var replacement = Child("Edit DJ sample");
        Field<ComboBox>(replacement, "SampleVoice").SelectedIndex = 1;
        Field<ComboBox>(replacement, "SampleBars").SelectedIndex = 0;
        Field<ComboBox>(replacement, "SamplePlays").SelectedIndex = 2;
        Check("a nested DJ replacement is available", ButtonIn(replacement, "Use in draft").IsEnabled);
        Activate(replacement, "Use in draft");
        Check("the replacement changes only the draft", WaitFor(() => ButtonIn(dialog, "Undo draft").IsEnabled, 10)
            && document.Snapshot == original && !task.IsCompleted);
        Activate(dialog, "Undo draft");
        Activate(dialog, "Disable");
        Wait(0.1);
        Picture("514-studio-dj", dialog);
        Check("a draft DJ layer can be re-enabled", ButtonIn(dialog, "Enable").IsEnabled);
        Activate(dialog, "Undo draft");
        Check("draft undo restores the sample", ButtonIn(dialog, "Disable").IsEnabled &&
            !ButtonIn(dialog, "Undo draft").IsEnabled);
        Activate(dialog, "Cancel");
        Check("cancelling the studio leaves both proposal and timeline intact",
            WaitFor(() => task.IsCompleted, 5) && !task.Result && second.StudioDraft == null && document.Snapshot == original);
        long revision = document.Revision;
        int oldTarget = document.Options.TargetSeconds;
        var apply = _window.MakeMix(studio: true, optimize: true);
        if (!WaitFor(() => _window.OwnedWindows.Any(w => w.Title?.StartsWith("Mix preview") == true), 60))
            throw new TimeoutException("The update preview did not open.");
        dialog = Dialog("Mix preview");
        Activate(dialog, "Use timeline");
        Activate(dialog, "Set target…");
        var time = Child("Target time");
        Field<TextBox>(time, "TargetMinutes").Text = "2:07";
        Activate(time, "Apply");
        Check("the new target is private until final Apply",
            WaitFor(() => Field<TextBlock>(dialog, "StudioDuration").IsVisible, 5) && document.Options.TargetSeconds == oldTarget);
        Activate(dialog, "Choose transitions…");
        pairs = Child("Choose transitions");
        Activate(pairs, "None");
        Field<CheckBox>(pairs, "ProtectPair").IsChecked = true;
        Check("an individual transition can be protected on the original timeline",
            WaitFor(() => ButtonIn(pairs, "Use in draft").IsEnabled, 10));
        Activate(pairs, "Use in draft");
        Wait(0.15);
        Activate(dialog, "Apply");
        Check("target and lock share a single timeline edit", WaitFor(() => apply.IsCompleted, 10) &&
            document.Revision == revision + 1 && document.Mix.Clips[1].LockTransition && document.Options.TargetSeconds == 127);
        if (document.Revision > revision) document.Undo();
        Check("one undo restores the entire pre-studio project", document.Snapshot == original);
        // Simulate closing after the last in-flight write, leaving recovery
        // available exactly as it would be after losing the process lease.
        var autosave = new StudioRecovery();
        autosave.Capture(plan.After);
        autosave.Capture(plan.StudioDraft!);
        var finished = autosave.Finish(clean: false);
        Check("Studio writes finish without holding the editor open", WaitFor(() => finished.IsCompletedSuccessfully, 10));
        var interrupted = RecoveryStore.Interrupted().SingleOrDefault(session => session.Name == "Mix Studio");
        try
        {
            Check("the recovery offer can reconstruct the latest unpublished Studio work",
                interrupted != null && Mix.FromJson(File.ReadAllText(interrupted.Files[0])).ToJson() == plan.StudioDraft!.ToJson());
        }
        finally { interrupted?.Discard(); }
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.15);
    }
}
