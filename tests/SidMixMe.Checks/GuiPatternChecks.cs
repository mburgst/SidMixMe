using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void PatternFeatures(TimelineView timeline, MixDocument document)
    {
        static T Part<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        var size = _window.ClientSize;
        var clip = document.Mix.Clips.First(c => c.Bpm is not null);
        document.Select(clip);
        string before = document.Snapshot;
        foreach (var (w, h) in new[] { (1024, 768), (1000, 660), (960, 600) })
        {
            _window.Width = w;
            _window.Height = h;
            Wait(0.15);
            timeline.Focus();
            Key(PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
            var editor = Dialog("Automation patterns");
            CheckPreview513(editor);
            Part<ComboBox>(editor, "PatternStart").SelectedIndex = 1;
            Part<ComboBox>(editor, "PatternLength").SelectedIndex = 2;
            Wait(0.1);
            Check($"pattern controls fit at {w} × {h}", editor.ClientSize.Height <= h &&
                editor.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string)
                    .All(b => Inside(b, editor)));
            if (w != 960) { Activate(editor, "Cancel"); continue; }
            Picture("58-patterns", editor);
            if (!_setlist)
            {
                Activate(editor, "B · Pattern");
                Check("automation preview plays a private draft", WaitFor(() => document.Monitor.IsLooping, 15) && document.Snapshot == before);
                Activate(editor, "Stop");
            }
            Part<ComboBox>(editor, "PatternSource").SelectedIndex = (int)PatternLane.Filter;
            Activate(editor, "Copy");
            Part<TextBox>(editor, "PatternName").Text = "Filter test";
            Activate(editor, "Save copy");
            Check("a named copy survives settings reload without changing the mix",
                Settings.Load().Patterns.Any(p => p.Name == "Filter test" && p.Lane == PatternLane.Filter) && before == document.Snapshot);
            var choices = Part<ComboBox>(editor, "PatternList");
            choices.SelectedIndex = 1;
            Part<ComboBox>(editor, "PatternLength").SelectedIndex = 2;
            Part<CheckBox>(editor, "PatternReverse").IsChecked = true;
            Activate(editor, "Paste");
            Check("paste edits the bass band", clip.Bass.Curve.Points.Count >= 2 && before != document.Snapshot);
            timeline.Focus();
            Key(PhysicalKey.A, RawInputModifiers.Control | RawInputModifiers.Shift);
            var bypass = Dialog("Automation patterns");
            Check("pattern routing, intensity and bypass fit the compact dialog",
                Inside(Part<Button>(bypass, "PatternToggle"), bypass) && Inside(Part<Slider>(bypass, "PatternAmount"), bypass) &&
                Inside(Part<ComboBox>(bypass, "PatternVoice"), bypass) && Inside(Part<ComboBox>(bypass, "PatternChip"), bypass));
            Part<ComboBox>(bypass, "PatternList").SelectedItem = "Energy Rise";
            Part<ComboBox>(bypass, "PatternLength").SelectedIndex = 2;
            Part<Slider>(bypass, "PatternAmount").Value = 75;
            Wait(0.1);
            Picture("59-combined", bypass);
            Activate(bypass, "Bypass");
            Check("bypass keeps the pattern available", clip.PatternTakes is [{ Enabled: false }]);
            document.Undo();
            document.Undo();
            Check("undo removes one entire pattern", before == document.Snapshot);
        }
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.15);
    }
}
