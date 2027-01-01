using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void TempoFeatures58(MixDocument document)
    {
        static T Part<T>(Window owner, string name) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        document.Select(document.Mix.Clips[0]);
        Wait(0.1);
        string before = document.Snapshot;
        Press("TempoAssistantButton");
        var editor = Dialog("Tempo assistant");
        var bands = Part<TempoBands>(editor, "TempoBands");
        var method = Part<ComboBox>(editor, "TempoMethod");
        Check("the tempo assistant compares only the neighbouring decks with compact alternatives",
            bands.Match != null && Inside(bands, editor) && Inside(method, editor) && method.ItemCount == 4 &&
            Inside(Part<Button>(editor, "TempoBridge"), editor));
        method.SelectedIndex = 2;
        Wait(0.1);
        Picture("519-tempo", editor);
        Check("changing the handover draft is isolated", document.Snapshot == before);
        method.SelectedIndex = 0;
        CheckPreview513(editor);
        var protect = Part<CheckBox>(editor, "ProtectTempo");
        var limit = Part<ComboBox>(editor, "TempoLimit");
        Check("tempo assistant fits with live reading, per-tune limit and protection",
            Inside(protect, editor) && Inside(limit, editor) && Inside(Part<TextBlock>(editor, "TempoReading"), editor)
            && editor.Bounds.Width <= _window.ClientSize.Width && editor.Bounds.Height <= _window.ClientSize.Height);
        limit.SelectedIndex = 3;
        protect.IsChecked = true;
        Wait(0.1);
        if (!_setlist)
        {
            Activate(editor, "B · Edited");
            Check("tempo protection preview leaves the timeline untouched",
                WaitFor(() => document.Monitor.IsLooping, 15) && before == document.Snapshot);
            Activate(editor, "Stop");
        }
        Picture("58-tempo-assistant", editor);
        Check("protection disables the limit and waits for Apply", !limit.IsEnabled && document.Snapshot == before);
        Activate(editor, "Apply");
        Check("linked protection restores the original tempo and disables both manual controls",
            document.Mix.Clips[0] is { ProtectTempo: true, TempoLimit: 6, ChangesTempo: false }
            && document.Mix.Setlist[0].ProtectTempo && !Named<Slider>("SpeedSlider").IsEnabled && !Named<Slider>("DriftSlider").IsEnabled);
        document.Undo();
        Check("one undo restores the exact state before changing the tempo policy", document.Snapshot == before);
        document.Select(document.Mix.Clips[0]);
        Wait(0.1);
        Press("TempoAssistantButton");
        editor = Dialog("Tempo assistant");
        Part<ComboBox>(editor, "TempoMethod").SelectedIndex = 3;
        Activate(editor, "Apply");
        Check("one click adopts the auditioned one-bar fade",
            document.Mix.Decks.OrderBy(c => c.Start).Skip(1).First().Transition is
                { Bars: 1, Tempo: TransitionTempo.Keep, Shape: TransitionShape.Linear });
        document.Undo();
        Check("one undo restores the entire mix after replacing the fade", document.Snapshot == before);

        Press("RangeButton");
        var markers = Dialog("Markers & range");
        var link = Part<ComboBox>(markers, "MarkerAnchor");
        link.SelectedIndex = 1;
        Part<TextBox>(markers, "MarkerAt").Text = "0:03";
        Part<TextBox>(markers, "MarkerName").Text = "Follow";
        Activate(markers, "Add");
        Wait(0.1);
        Picture("58-follow", markers);
        Check("the project and tune marker choices fit", Inside(link, markers) && link.ItemCount == document.Mix.Clips.Count + 1);
        Activate(markers, "Apply");
        Check("the marker dialog binds a position to the first tune",
            document.Mix.Markers.Any(m => m.Name == "Follow" && m.Anchor?.ClipId == document.Mix.Clips[0].Id));
        document.Undo();
        Check("marker binding is undoable", document.Snapshot == before);
    }
}
