using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void EditingFeatures57(TimelineView timeline, MixDocument document)
    {
        static T Part<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        string before = document.Snapshot;
        string[] ids = [.. document.Mix.Setlist.Select(c => c.Id)];
        var list = Named<ListBox>("SetlistBox");
        void SelectRow(int index, RawInputModifiers keys = RawInputModifiers.None)
        {
            var row = list.ContainerFromIndex(index)!;
            var at = row.TranslatePoint(new Point(68, 10), _window)!.Value;
            _window.MouseMove(at);
            _window.MouseDown(at, MouseButton.Left, keys);
            _window.MouseUp(at, MouseButton.Left, keys);
        }
        Wait(0.2);
        SelectRow(0);
        SelectRow(1, RawInputModifiers.Shift);
        Check("Shift selects a continuous setlist block", list.Selection.Count == 2);
        SelectRow(2, RawInputModifiers.Control);
        Check("Ctrl-click extends a block to a repeated tune", list.Selection.Count == 3);
        SelectRow(0, RawInputModifiers.Control);
        Check("only the chosen occurrences stay selected", list.Selection.Count == 2);
        Key(PhysicalKey.F2);
        var edit = Dialog("Edit selected tunes");
        Part<ComboBox>(edit, "BlockLength").SelectedIndex = 3;
        Part<TextBox>(edit, "BlockSeconds").Text = "0";
        Activate(edit, "Apply");
        Check("an invalid block length leaves every row untouched", edit.IsVisible && document.Snapshot == before);
        Part<TextBox>(edit, "BlockSeconds").Text = "21";
        Part<ComboBox>(edit, "BlockPin").SelectedIndex = 1;
        Part<ComboBox>(edit, "BlockLevel").SelectedIndex = 1;
        Part<ComboBox>(edit, "BlockDown").SelectedIndex = 2;  // 0% slower
        Part<ComboBox>(edit, "BlockUp").SelectedIndex = 14;   // 12% faster
        Wait(0.1);
        Check("correcting a block length enables Apply again",
            edit.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Apply").IsEnabled);
        Picture("57-block", edit);
        Activate(edit, "Apply");
        Check("one block edit sets pins, trim and level only for the two selected copies",
            document.Mix.Setlist.Skip(1).All(c => c.MaxSeconds == 21 && c.Pinned && c.SkipLeveling) &&
            document.Mix.Setlist[0].MaxSeconds != 21 && list.Selection.Count == 2);
        Check("F2 sets independent limits on just the selected occurrences",
            document.Mix.Setlist[0].Directional == null &&
            document.Mix.Setlist.Skip(1).All(c => c.Directional == new TempoBounds(0, 12)));
        string edited = document.Snapshot;
        Wait(0.15);
        list.Focus();
        Key(PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Check("moving the selected block preserves its internal order", document.Mix.Setlist.Select(c => c.Id)
            .SequenceEqual(new[] { ids[1], ids[2], ids[0] }));
        Key(PhysicalKey.D, RawInputModifiers.Control);
        Check("duplicate block uses independent occurrence IDs and retains the selection",
            document.Mix.Setlist.Count == 5 && document.Mix.Setlist.Select(c => c.Id).Distinct().Count() == 5 &&
            list.Selection.Count == 2 && document.Mix.Setlist[2].MaxSeconds == 21);
        Key(PhysicalKey.Delete);
        Check("a single Delete removes both new copies", document.Mix.Setlist.Count == 3);
        Key(PhysicalKey.H, RawInputModifiers.Control);
        var history = Dialog("Edit history");
        var states = Part<ListBox>(history, "HistoryStates");
        states.SelectedIndex -= 3;
        Picture("57-history", history);
        Activate(history, "Go to state");
        Check("the named history jumps directly to the edited block", document.Snapshot == edited && document.CanRedo);
        document.Undo();
        Check("a block edit undoes in one step", document.Snapshot == before);
        _window.DropBlock([ids[1], ids[2]], 0);
        Check("dropping a block at the start respects source order", document.Mix.Setlist[2].Id == ids[0]);
        document.Undo();
        timeline.Focus();
        Key(PhysicalKey.T, RawInputModifiers.Control);
        Activate(Dialog("Transitions"), "Compare…");
        var compare = Dialog("Transition assistant");
        var choices = Part<ListBox>(compare, "TransitionChoices");
        Check("the assistant shows ranked, playable options and preserves the mix",
            choices.ItemCount >= 4 && choices.Items[0] is TransitionChoice { Settings: null } &&
            document.Snapshot == before && Inside(choices, compare));
        if (!_setlist)
        {
            Activate(compare, "Loop");
            Check("audition alternatives without touching the actual transition", WaitFor(() => document.Monitor.IsLooping, 15));
        }
        choices.SelectedItem = choices.Items.OfType<TransitionChoice>().First(c => c.Name == "Echo Out");
        choices.Focus();
        void CompareKey(PhysicalKey key)
        {
            compare.KeyPressQwerty(key, RawInputModifiers.None);
            compare.KeyReleaseQwerty(key, RawInputModifiers.None);
            Wait(0.06);
        }
        CompareKey(PhysicalKey.A);
        Check("A switches to the original transition while preserving the edit", choices.SelectedIndex == 0 &&
            document.Snapshot == before && (_setlist || document.Monitor.IsLooping));
        CompareKey(PhysicalKey.B);
        var level = Part<CheckBox>(compare, "ChoiceLevel");
        var auto = Part<CheckBox>(compare, "ChoiceAuto");
        var interval = Part<ComboBox>(compare, "ChoiceInterval");
        level.IsChecked = true;
        auto.IsChecked = true;
        Check("B restores the last alternative and the A/B options fit the dialog",
            choices.SelectedItem is TransitionChoice { Name: "Echo Out" } && Inside(level, compare) && Inside(auto, compare)
            && interval.SelectedItem as string == "8 bars" && Inside(interval, compare));
        var protect = Part<CheckBox>(compare, "ProtectChoice");
        protect.IsChecked = true;
        Check("transition assistant names the routing and local conflicts before locking",
            Inside(protect, compare) && Inside(Part<TextBlock>(compare, "ChoiceMusic"), compare)
            && Part<TextBlock>(compare, "ChoiceMusic").Text?.Contains("Echo") == true
            && Inside(Part<TextBlock>(compare, "ChoiceConflicts"), compare));
        Picture("57-assistant", compare);
        Activate(compare, "Apply");
        Check("the chosen fade applies in one step and stops the private loop",
            document.Mix.Clips[0].FadeOut?.Echo == true && document.Mix.Clips[1].LockTransition && WaitFor(() => !document.Monitor.IsLooping, 5));
        document.Undo();
        Check("assistant undo restores the exact original arrangement", document.Snapshot == before);
        TimelineFeatures59(timeline, document);
    }
}
