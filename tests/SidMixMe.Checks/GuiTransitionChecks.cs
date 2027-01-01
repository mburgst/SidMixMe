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
        var oldPoint = Part<NumericUpDown>(editor, "MixOut");
        var newPoint = Part<NumericUpDown>(editor, "MixIn");
        var voices = Part<ComboBox>(editor, "VoiceTransition");
        var snap = Part<ComboBox>(editor, "PointSnap");
        Check("transition markers, snap and SID handovers are on screen", Inside(oldPoint, editor) && Inside(newPoint, editor)
            && Inside(snap, editor) && Inside(voices, editor) && voices.ItemCount == 7);
        Activate(editor, "Suggest");
        Activate(editor, "Reset points");
        var upper = Part<TransitionWave>(editor, "OutgoingWave");
        var interval = Part<ComboBox>(editor, "CompareInterval");
        interval.SelectedIndex = 0;
        Check("two through thirty-two bar A/B intervals fit beside the preview controls",
            interval.ItemCount == 5 && Inside(interval, editor) && Inside(Part<CheckBox>(editor, "AutoCompare"), editor));
        var regions = Part<ComboBox>(editor, "HandoverRegions");
        Check("transition estimates include a keyboard-accessible span list",
            upper.Spans.Count > 0 && regions.ItemCount == upper.Spans.Count + 1 && Inside(regions, editor));
        if (upper.Spans.Count > 0)
        {
            int marked = Enumerable.Range(0, upper.Spans.Count).FirstOrDefault(i => upper.Spans[i].Risk == HandoverRisk.Clash);
            if (!_setlist)
            {
                var span = upper.Spans[marked];
                double middle = upper.ScreenX((span.From + span.To) * 0.5);
                var point = upper.TranslatePoint(new Point(middle, upper.Bounds.Height - 3), editor)!.Value;
                editor.MouseMove(point);
                editor.MouseDown(point, MouseButton.Left);
                editor.MouseUp(point, MouseButton.Left);
            }
            else regions.SelectedIndex = marked + 1;
            Wait(0.1);
            var correction = Part<ComboBox>(editor, "HandoverFix");
            Check("auditioning a marked region offers private corrections at compact size",
                regions.SelectedIndex == marked + 1 && upper.SelectedSpan == marked && Inside(correction, editor) && correction.ItemCount == 6 &&
                (_setlist || document.Monitor.IsLooping));
            Picture("510-conflicts", editor);
            correction.SelectedItem = "Melody swap";
            Check("a proposed correction edits B without changing the mix", voices.SelectedIndex == (int)VoiceTransition.MelodySwap &&
                document.Snapshot == before && document.Revision == revision);
        }
        decimal? prior = oldPoint.Value;
        var grab = upper.TranslatePoint(new Point(upper.Bounds.Width * 0.21, 10), editor)!.Value;
        editor.MouseMove(grab);
        editor.MouseDown(grab, MouseButton.Left);
        editor.MouseMove(grab + new Point(-14, 0), RawInputModifiers.LeftMouseButton);
        editor.MouseUp(grab + new Point(-14, 0), MouseButton.Left);
        Wait(0.1);
        Check("a waveform drag changes the outgoing marker without editing the timeline",
            oldPoint.Value != prior && document.Revision == revision);
        newPoint.Value = 1.234m;
        voices.SelectedIndex = (int)VoiceTransition.DrumsOnly;
        Part<ComboBox>(editor, "OutgoingVoice").SelectedIndex = 2;
        Wait(0.1);
        Picture("27-transition-voices", editor);
        Check("an off-grid point and a chosen voice update the private audition",
            newPoint.Value == 1.234m && voices.SelectedIndex == (int)VoiceTransition.DrumsOnly
            && Part<ComboBox>(editor, "OutgoingVoice").SelectedIndex == 2 && document.Mix.ToJson() == before
            && editor.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Apply").IsEnabled);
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
        DjStyle515(document);
    }
}
