using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void Highlights512(MixDocument document)
    {
        Size size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.15);
        _window.ShowHighlights(document.Mix.Setlist[0]);
        var dialog = Dialog("Must Play");
        TextBox Field(string name) => dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name);
        Field("HighlightFrom").Text = "0:12,5";
        Field("HighlightTo").Text = "0:19";
        Activate(dialog, "Add range");
        Field("HighlightFrom").Text = "25";
        Field("HighlightTo").Text = "30";
        Activate(dialog, "Add range");
        Wait(0.15);
        Picture("512-highlights", dialog);
        Activate(dialog, "Apply");
        Wait(0.1);
        Check("two source highlights can be added together",
            document.Mix.Setlist[0].MustPlay is [{ From: 12.5, To: 19 }, { From: 25, To: 30 }]);
        document.Undo();
        Check("one undo removes the two highlights", document.Mix.Setlist[0].MustPlay == null);
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.15);
    }

    private static void Selective512(MixDocument document)
    {
        var task = _window.MakeMix(warningsOnly: true);
        if (!WaitFor(() => _window.OwnedWindows.Any(w => w.Title?.StartsWith("Choose transitions") == true), 60))
        {
            Check("the selective preview opens", false);
            return;
        }
        var dialog = Dialog("Choose transitions");
        CheckPreview513(dialog);
        Activate(dialog, "All editable");
        var fields = dialog.GetVisualDescendants().OfType<CheckBox>().ToList();
        fields.Single(c => c.Name == "ProtectPair").IsChecked = true;
        Check("only the latest selection is ready to apply", WaitFor(() =>
            dialog.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Apply selection") && b.IsEnabled), 10));
        Picture("512-pairs", dialog);
        Check("the transition can be selected individually", fields.Single(c => c.Name == "SelectPair").IsChecked == true);
        Activate(dialog, "Apply selection");
        Check("the transition protection is applied with the selection",
            WaitFor(() => task.IsCompleted && document.Mix.Clips[1].LockTransition, 10));
        document.Undo();
        Check("undo also removes the new protection", !document.Mix.Clips[1].LockTransition);
        Highlights513(document);
        TargetAssistant513();
        Studio514(document);
    }

    private static void TargetAssistant513()
    {
        Size size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.1);
        var plan = PlanningChecks512.TimeProposal();
        var task = _window.ChooseTargetEdits(_window, plan);
        var dialog = Dialog("Target assistant");
        var include = dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "TimeInclude");
        var apply = dialog.GetVisualDescendants().OfType<Button>().Single(c => Equals(c.Content, "Apply mix"));
        Check("target suggestions fit the compact preview", WaitFor(() => include.IsChecked == true && Inside(apply, dialog), 10));
        Picture("513-target", dialog);
        Activate(dialog, "Clear all");
        Check("discarded time changes cannot be applied", !apply.IsEnabled && include.IsChecked == false);
        include.IsChecked = true;
        Check("adjustments rebuild before applying", WaitFor(() => apply.IsEnabled, 10));
        Activate(dialog, "Apply mix");
        Check("accepting one suggestion changes the draft and keeps the original plan",
            WaitFor(() => task.IsCompleted, 5) && task.Result && plan.Timed is { } adjusted &&
            AutoMix.Duration(adjusted.Clips) == plan.After.Options!.TargetSeconds &&
            AutoMix.Duration(plan.After.Clips) == plan.Proposed.Duration);
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.1);
    }
}
