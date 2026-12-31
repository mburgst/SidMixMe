using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;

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
