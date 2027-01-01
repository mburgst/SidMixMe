using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void Workspace515(MixDocument document)
    {
        Size size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.18);
        string initial = document.Snapshot;
        Key(PhysicalKey.F6);
        Window dialog = Dialog("Workspace");
        T Get<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Get<TextBox>("LayoutName").Text = "Two decks";
        Activate(dialog, "Save current layout");
        Get<ComboBox>("WorkspaceMode").SelectedIndex = 0;
        Wait(0.1);
        Picture("515-workspace", dialog);
        Activate(dialog, "Apply");
        Wait(0.2);
        Check("guided tools fit at 960 x 600 and selecting the workspace is not an edit",
            !Named<StackPanel>("ModeTools", hidden: true).IsVisible && Inside(Named<Button>("GuideNext"), _window)
            && document.Snapshot == initial);
        Picture("515-guided");
        Key(PhysicalKey.F6);
        dialog = Dialog("Workspace");
        Check("the new layout is available", Get<ComboBox>("SavedLayouts").ItemCount > 0);
        Activate(dialog, "Load");
        Activate(dialog, "Apply");
        Wait(0.15);
        Check("restoring the expert workspace keeps all project data", Named<StackPanel>("ModeTools").IsVisible &&
            !Named<StackPanel>("GuideTools", hidden: true).IsVisible && document.Snapshot == initial);

        Key(PhysicalKey.T, RawInputModifiers.Control | RawInputModifiers.Shift);
        dialog = Dialog("Tempo overview");
        var list = Get<ListBox>("TempoRows");
        list.SelectedIndex = 0;
        Check("each deck has an editable tempo row", Inside(list, dialog) && list.ItemCount == 2);
        Get<TextBox>("MaxSlower").Text = "4";
        Get<TextBox>("MaxFaster").Text = "12";
        Activate(dialog, "Apply limits");
        var clip = document.Mix.Decks.First();
        var bounds = new TempoBounds(4, 12);
        Check("independent limits round-trip with the timeline and linked source",
            Mix.FromJson(document.Snapshot).Clips[0].Directional == bounds &&
            document.Mix.Setlist[0].Directional == bounds &&
            Math.Abs(Blend.LimitedSpeed(clip, 0.6, document.Options.Blend) - 0.96) < 1e-6 &&
            Math.Abs(Blend.LimitedSpeed(clip, 1.4, document.Options.Blend) - 1.12) < 1e-6);
        Get<TextBox>("SectionBpm").Text = "112.5";
        Activate(dialog, "Set BPM");
        Wait(0.1);
        double? Centre() => TempoReading.At(clip, TempoOverview.Position(clip, 1)).Current;
        Check("editing the middle BPM changes the playback rate", Math.Abs((Centre() ?? 0) - 112.5) < 0.01);
        Picture("515-tempo", dialog);
        Check("original, base, playback and full-length tempo graph fit at 960 x 600",
            Inside(Get<TempoGraph>("TempoGraph"), dialog) && Get<TextBlock>("LiveSectionBpm").Text is { } live &&
            live.Contains("Base") && live.Contains("Playback") && Inside(dialog.GetVisualDescendants().OfType<Button>()
                .Single(c => c.Content is "Clear tempo on all tunes"), dialog));
        Picture("516-tempo", dialog);
        Activate(dialog, "Original in section");
        Check("restore an original section only", Math.Abs((Centre() ?? 0) - (clip.Bpm ?? -1)) < 0.01);
        Activate(dialog, "Close");
        Wait(0.1);
        document.JumpHistory(-3);
        Check("section and directional limits undo together", document.Snapshot == initial);
        Key(PhysicalKey.T, RawInputModifiers.Control | RawInputModifiers.Shift);
        dialog = Dialog("Tempo overview");
        Get<ListBox>("TempoRows").SelectedIndex = 0;
        int previous = document.History.Past;
        Get<TextBox>("SectionBpm").Text = "112.5";
        Activate(dialog, "Set BPM");
        Activate(dialog, "Remove tempo changes");
        Check("complete reset leaves no generated or manual tempo moves",
            !MixDocument.HasTempoChanges(document.Mix.Decks.First()));
        Activate(dialog, "Protect original");
        Check("permanent protection reaches the linked entry and disables point edits",
            document.Mix.Decks.First().ProtectTempo && document.Mix.Setlist[0].ProtectTempo &&
            !Get<TextBox>("SectionBpm").IsEnabled);
        Activate(dialog, "Allow tempo edits");
        Activate(dialog, "Close");
        Wait(0.1);
        document.JumpHistory(previous - document.History.Past);
        Check("tempo reset and protection can be undone", document.Snapshot == initial);
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.1);
    }
}
