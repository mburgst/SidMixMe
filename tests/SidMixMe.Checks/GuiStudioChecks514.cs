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
        Activate(dialog, "Target assistant…");
        var target = Child("Target assistant");
        Check("time adjustment stays available after locking a pair",
            WaitFor(() => ButtonIn(target, "Use in draft").IsEnabled, 10));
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
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.15);
    }
}
