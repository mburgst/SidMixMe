using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;

namespace SidMixMe.Gui;

/// <summary>What keys and mouse do, on one page.</summary>
internal sealed class HelpWindow : Window
{
    private static readonly (string Title, (string Keys, string What)[] Rows)[] Left =
    [
        ("Play", [
            ("Ctrl+K", "Find a command, check its shortcut or star it"),
            ("Ctrl+Shift+B", "Sort, select, tag or mix browser results"),
            ("Ctrl+Shift+V", "Compare, copy or rename mix variants and queue several exports"),
            ("Mix overview", "Click to seek, drag to pan. Right-click for tempo, loudness or SID activity"),
            ("Ctrl+H", "Jump through edit history. Right-click Undo or Redo for the same list"),
            ("Setlist blocks", "Ctrl or Shift-click, F2 to edit, Ctrl+D to duplicate, Alt+Up/Down to move"),
            ("Timeline blocks", "In Move, Ctrl or Shift-click or drag a box. Ctrl+D copies. Shift+Del closes a gap up to the next lock"),
            ("A, B", "Compare transitions while looping. Match level affects preview only"),
            ("Ctrl+Shift+M", "Markers and range. Shift-drag the ruler to select a range"),
            ("Marker position", "Link a marker to a tune to follow moves and tempo edits"),
            ("Ctrl+L", "Loop the selected range. Ctrl+, and Ctrl+. jump between markers"),
            ("Space", "Play and stop"), ("Home, End", "To the start, to the end"), ("Ctrl+Left, Right", "Playhead a beat back or on, with Shift a bar"),
            (", and .", "To the cue before, to the next one"), ("P, Shift+P", "Hear the transition once or repeat it"), ("Ctrl+T", "Review transitions, loop or edit a pair")]),
        ("The chosen tune", [
            ("Ctrl+Shift+R", "Record, punch in, edit and compare automation curves"),
            ("Ctrl+Shift+U", "Correct SID voice roles by section, solo or mute by role"),
            ("Ctrl+Alt+1 to 8", "Jump to a named hot cue. Open Beat grid to edit cues and timing anchors"),
            ("Ctrl+Shift+A", "Copy combined curves, route voices, adjust pattern strength and bypass edits"),
            ("Shift+L", "Find a loop, refine its seam or repeat a single SID voice"),
            ("Tempo…", "Inspect speed changes or protect the original. Double-click a timeline BPM to reset"),
            ("Up, Down", "Choose the tune before or after"), ("Left, Right", "Move it by a beat, with Alt by 5 ms"), ("Ctrl+Up, Down", "Move it to another lane"),
            ("I, O", "Cut off its start or end at the playhead"), ("D", "Divide it at the playhead"), ("L", "Loop 4 bars from the playhead, again to remove"),
            ("M, S", "Mute, solo"), ("Alt+1 to 8", "Mute a voice, with Shift solo"), ("X", "Blend it in from the tune before"), ("H, K", "Match its beat, match its key"), ("R, Shift+R", "Reset tempo for this tune or for all tunes"),
            ("C, B, T", "Cue, first beat of a bar, tap the tempo"), ("E", "Its chip sound: engine, chip, filter"), ("Ctrl+D, Del", "Duplicate, remove")]),
        ("Curves", [
            ("1 2 3 4", "Move, volume, tempo, loop"), ("5 6 7 8", "Bass, mid, treble, filter"), ("Alt+Up, Down", "Raise or lower the curve at the playhead"),
            ("Alt+Del", "Remove the curve's point at the playhead"), ("V, Shift+V", "In volume and loop: the next voice, the one before")]),
        ("Transitions", [
            ("Coloured strip", "Hear a possible clash and try a correction"),
            ("Compare…", "Loop ranked alternatives or look for a bridge between linked neighbours"),
            ("Guided check", "Play through all pairs or warnings only. Mark checked, skip or edit"),
            ("Edit, Loop", "Watch both waveforms and adjust the length, fade, tempo and bass swap as they play"),
            ("A, B buttons", "Compare the original and the edit"),
            ("Preset", "Pick one of seven styles or name your settings and choose Save preset"),
            ("Apply, Cancel", "Keep the edit as one undo step or discard it"),
            ("Right-click a tune", "Lock the tune or its incoming transition against automatic changes")]),
        ("Audio and export", [
            ("Recent → Repair", "Find missing or changed SID files and review replacements"),
            ("Audio status", "Choose main and headphone outputs. Increase the buffer for dropouts"),
            ("Check mix", "Review warnings, jump to a passage and check the final audio before export"),
            ("Device missing", "Reconnect it or select another to resume"),
            ("Ctrl+E", "Choose an audio file to see its estimated size, add tags and export chapters or separate tunes"),
            ("Companion files", "Choose a new mix name if a CUE sheet, timestamp list or tracks folder already exists")])
    ];

    private static readonly (string Title, (string Keys, string What)[] Rows)[] Right =
    [
        ("Loops, after 4", [
            ("L", "Loop 4 bars of the tune or the chosen voice"), ("Shift+Left, Right", "A beat shorter or longer"), ("Alt+Up, Down", "Once more or less"), ("Alt+Del", "Remove the loop")]),
        ("Setlist", [
            ("F6", "Guided or expert workspace, presets, layouts and starred shortcuts"),
            ("Ctrl+Shift+T", "Edit entry, main and exit BPM or restore a section. Set separate automatic limits"),
            ("Setlist heading", "Manage named setlists, transfer tunes and import or export M3U8, CSV and JSON"),
            ("Studio drafts", "Save and compare local drafts. Use Ctrl+K to open one as a new project"),
            ("F3", "Find a bridge before the selected tune. Preview both transitions"),
            ("Double-click", "Reveal the linked timeline tune or add it if it is new"),
            ("Ctrl+F in setlist", "Filter by tune, #subtune, BPM, key or status. Duplicates matches identical SID data and song"),
            ("DJ overview", "Right-click the navigator. Select a deck or sample and check red conflicts"),
            ("Mix preview", "Change transitions, samples and duration in Studio. Undo draft steps or apply them together"),
            ("Best order", "Compare and hear a proposal, then apply it to the setlist"),
            ("Energy goal", "Choose a profile in Options or set five levels for Best order"),
            ("Shift+F3", "Compare replacements and hear both transitions. Use the timeline menu to update the mix too"),
            ("Target time", "Set a duration in Options. Use Target assistant in the preview to hear and choose adjustments"),
            ("Smart transitions", "Let the mixer choose a transition for each pair"),
            ("Beat grid", "Right-click a setlist tune to check the beat and preview a metronome"),
            ("Analyse library", "Open Folders to scan a collection in the background"),
            ("Ctrl+Shift+E", "Open the export queue. Use Run next, Up and Down to reorder waiting jobs"),
            ("Ctrl+Shift+F", "Open collections and rate the selected song. Name a filter to save a smart playlist"),
            ("Ctrl+Alt+M", "Quick Mix with current estimates. Ctrl+M optimises the draft"),
            ("Must Play", "Alt-drag a tune header in Move mode. Drag the ends, Ctrl for bars, Shift for free placement. Click to hear it"),
            ("Choose transitions", "Compare or protect individual pairs in the update preview"),
            ("DJ samples", "Open Sample library in Options to save voices, hear them in context and drag them onto the mix"),
            ("Voice roles", "Click a coloured timeline section to inspect or correct it"),
            ("Ctrl+I, Ctrl+M", "Add SID files, make or update the mix"), ("Alt+Up, Down", "Move a tune up or down"), ("Enter, Ctrl+Enter", "Listen, add to the mix"), ("F2", "Set length, pin a position or exclude a tune from Match loudness"), ("Del", "Remove"), ("Right-click", "Choose another song of the tune"),
            ("Coloured dot", "Hover for the transition rating. Green fits, amber needs adjustment, red is difficult, grey is pending"),
            ("≈", "Estimated mix time. Hover for the full source time"),
            ("Best order", "Weigh tempo limits, overlap, key, loudness and repeats. Keep the first tune and pins in place"),
            ("Match loudness", "Enable in Options to balance perceived volume when building the mix"),
            ("Update mix", "Keep manual edits. Rebuild all starts over and requires unlocked tunes and transitions")]),
        ("Tune browser", [
            ("Star, ✓", "Mark a favourite, see files already in the project"),
            ("F2 or right-click", "Listen to subtunes and choose one with Use song"),
            ("Filter", "Favourites, recently heard, composer, BPM or key"),
            ("BPM and key", "Analysis is saved for each song. Narrow the search to check up to 200 more matches")]),
        ("View and files", [
            ("+, -, F", "Zoom, whole mix"), ("Page up, down", "Scroll"), ("G", "Snap to the beat on or off"), ("Ctrl+Z, Ctrl+Y", "Undo, redo"),
            ("Ctrl+N, O, S, E", "New, open, save, export"), ("Ctrl+Shift+O", "Recent projects and recovery"), ("Ctrl+F", "Search the focused setlist or the tune browser"), ("Enter, Ctrl+Enter", "In the list: listen, put into the setlist"), ("Ctrl+Shift+Enter", "Straight to the end of the mix"),
            ("Esc", "Give up a drag; back to the timeline"), ("Tab, Enter", "Go through the buttons, press one"), ("Arrows, 0", "On a slider: change it, back to normal")]),
        ("Mouse", [
            ("Wheel", "Scroll, with Ctrl zoom, with Alt up and down"), ("Middle button", "Drag the view"), ("Right-click", "Menu; on a point or loop, remove it"),
            ("Shift while dragging", "No snapping"), ("Double-click a slider", "Back to normal")])
    ];

    public HelpWindow(Size available)
    {
        (Title, SizeToContent, CanResize) = ("Keys and mouse - SidMixMe", SizeToContent.Height, false);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(1120, available.Width - 32);
        var right = Column(Right);
        Grid.SetColumn(right, 1);
        var scroll = new ScrollViewer
        {
            Focusable = true, MaxHeight = available.Height - 32,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 24,
                Margin = new Thickness(18, 6, 24, 16), Children = { Column(Left), right }
            }
        };
        Content = scroll;
        Opened += (_, _) => scroll.Focus();
        KeyDown += (_, e) => { if (e.Key is Key.Escape or Key.F1 or Key.Enter) Close(); };
    }

    private static StackPanel Column((string Title, (string Keys, string What)[] Rows)[] groups)
    {
        var column = new StackPanel { Spacing = 3 };
        foreach ((string title, (string Keys, string What)[] rows) in groups)
        {
            column.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = Brush.Parse(Colours.Accent), Margin = new Thickness(0, 10, 0, 2) });
            foreach ((string keys, string what) in rows)
                column.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("142,*"), ColumnSpacing = 6,
                    Children =
                    {
                        new TextBlock { Text = keys, Foreground = Brush.Parse(Colours.Warning), TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = what, [Grid.ColumnProperty] = 1, TextWrapping = TextWrapping.Wrap }
                    }
                });
        }
        return column;
    }
}
