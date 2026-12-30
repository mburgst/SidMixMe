using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void GuideFeatures(MixDocument document)
    {
        TempoFeatures58(document);
        static T Part<T>(Window owner, string name) where T : Control =>
            owner.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        static Window OpenGuides(Window grid)
        {
            Activate(grid, "Hot cues & anchors…");
            Wait(0.25);
            return grid.OwnedWindows.Single(w => w.Title?.StartsWith("Hot cues") == true);
        }
        var timeline = _window.GetVisualDescendants().OfType<TimelineView>().Single();
        var navigator = Named<MixNavigator>("Navigator");
        double height = timeline.Bounds.Height;
        foreach (var mode in new[] { NavigatorMode.Energy, NavigatorMode.Loudness, NavigatorMode.Tempo })
        {
            navigator.Switch(mode);
            Wait(0.1);
            Check($"{mode} profile keeps the timeline area", Inside(navigator, _window) && timeline.Bounds.Height == height);
        }
        Picture("57-tempo");
        navigator.Switch(NavigatorMode.Timeline);
        var original = document.Snapshot;
        document.Select(document.Mix.Clips[0]);
        Press("GridButton");
        var grid = Dialog("Beat grid");
        var editor = OpenGuides(grid);
        Check("all eight cues and the phrase picker fit in a compact editor",
            editor.Bounds.Width <= _window.ClientSize.Width && editor.Bounds.Height <= _window.ClientSize.Height &&
            editor.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string).All(b => Inside(b, editor))
            && Part<Button>(editor, "Hot7").IsEffectivelyVisible
            && Part<ComboBox>(editor, "PhraseList") is { ItemCount: > 0, PlaceholderText: "Choose a phrase" });
        Part<TextBox>(editor, "GuideTime").Text = "8.125";
        Part<TextBox>(editor, "HotName").Text = "Bass";
        Part<ComboBox>(editor, "HotColour").SelectedIndex = 5;
        Part<ComboBox>(editor, "HotRole").SelectedIndex = (int)HotCueKind.Drop;
        Activate(editor, "Set cue");
        Part<TextBox>(editor, "AnchorTempo").Text = "113";
        Activate(editor, "Set downbeat");
        Wait(0.1);
        Picture("57-guides", editor);
        Activate(editor, "Use edits");
        Wait(0.2);
        Check("nested guide edits wait for the parent Apply", document.Snapshot == original);
        Activate(grid, "Apply");
        var first = document.Mix.Clips[0];
        Check("cue and anchor reach the linked setlist row and future additions reuse the hot cue",
            first.GridAnchors is [{ At: 8.125, Bpm: 113 }] && first.HotCues is [{ Name: "Bass", Colour: 5, Kind: HotCueKind.Drop }] &&
            document.Mix.Setlist[0].GridAnchors is [{ Bpm: 113 }] &&
            document.NewClip(first.File, first.Song).HotCues is [{ Slot: 0, At: 8.125, Kind: HotCueKind.Drop }]);
        timeline.Focus();
        Key(PhysicalKey.Digit1, RawInputModifiers.Control | RawInputModifiers.Alt);
        // The playhead follows the transport on the next display tick.
        Check("Ctrl+Alt+1 finds a named cue at the arranged time",
            WaitFor(() => Math.Abs(timeline.Playhead - MixDocument.PlaceOf(first, 8.125)) < 0.001, 3));
        Press("GridButton");
        grid = Dialog("Beat grid");
        editor = OpenGuides(grid);
        Activate(editor, "Clear");
        Activate(editor, "Use edits");
        Wait(0.2);
        Activate(grid, "Apply");
        Check("clearing the final hot cue forgets it on future additions", document.NewClip(first.File, first.Song).HotCues is null);
        document.Undo();
        document.Undo();
        Check("one undo per guide edit restores the exact earlier mix", document.Snapshot == original);
    }
}
