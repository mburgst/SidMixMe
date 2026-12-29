using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void ReviewEditor(TimelineView timeline, MixDocument document)
    {
        Window OpenEditor()
        {
            timeline.Focus();
            Key(PhysicalKey.T, RawInputModifiers.Control);
            var review = Dialog("Transitions");
            Activate(review, "Edit");
            return Dialog("Edit transition");
        }
        static T Part<T>(Window editor, string name) where T : Control =>
            editor.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

        string before = document.Snapshot;
        long revision = document.Revision;
        var editor = OpenEditor();
        var preset = Part<ComboBox>(editor, "TransitionPreset");
        Check("two waveform lanes and the built-in choices are visible",
            editor.GetVisualDescendants().OfType<TransitionWave>().Count(w => Inside(w, editor)) == 2
            && TransitionPreset.BuiltIn.All(p => preset.Items.Contains(p.Name)));
        preset.SelectedItem = "Echo Out";
        if (!_setlist)
        {
            Activate(editor, "Loop");
            Check("the private audition plan plays in a loop", WaitFor(() => document.Player.IsLooping, 5));
        }
        Part<Slider>(editor, "TransitionBars").Value = 3;
        Part<ComboBox>(editor, "TransitionTempo").SelectedIndex = (int)TransitionTempo.Keep;
        Part<CheckBox>(editor, "TransitionBass").IsChecked = true;
        Activate(editor, "A · Original");
        Wait(0.1);
        Activate(editor, "B · Edited");
        Wait(0.1);
        Check("A/B and live edits leave the document and its undo history alone",
            (_setlist || document.Player.IsLooping) && document.Mix.ToJson() == before && document.Revision == revision);
        string name = "Test " + Guid.NewGuid().ToString("N")[..8];
        Part<TextBox>(editor, "PresetName").Text = name;
        Activate(editor, "Save preset");
        Picture("27-transition-editor", editor);
        Activate(editor, "Cancel");
        Check("Cancel stops audition and discards all edits", WaitFor(() => !document.Player.IsLooping, 5)
            && document.Mix.ToJson() == before && document.Revision == revision);

        editor = OpenEditor();
        Part<ComboBox>(editor, "TransitionPreset").SelectedItem = name;
        Check("a saved preset is available on reopening the transition",
            Part<Slider>(editor, "TransitionBars").Value == 3 && Part<CheckBox>(editor, "TransitionBass").IsChecked == true
            && Part<ComboBox>(editor, "TransitionTempo").SelectedIndex == (int)TransitionTempo.Keep
            && Part<ComboBox>(editor, "TransitionShape").SelectedIndex == (int)TransitionShape.EchoOut);
        Activate(editor, "Apply");
        Check("Apply changes this transition in one step", !editor.IsVisible && document.Revision == revision + 1
            && document.Mix.Clips[0].FadeOut?.Echo == true
            && document.Mix.Clips[1].Transition == new TransitionSettings(3, TransitionShape.EchoOut, TransitionTempo.Keep, true)
            && document.Mix.Clips[2].Transition is null);
        document.Undo();
        Check("one Undo restores the previous timeline", document.Mix.ToJson() == before);
    }
}
