using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    // WorkingArea excludes the taskbar or dock. Leave room for the native window frame too.
    internal void FitToScreen(Size area)
    {
        if (area.Width <= 24 || area.Height <= 56) return;
        MinWidth = Math.Min(MinWidth, area.Width - 24);
        MinHeight = Math.Min(MinHeight, area.Height - 56);
        Width = Math.Min(1360, area.Width - 24);
        Height = Math.Min(860, area.Height - 56);
    }

    private bool _compact;

    private void ArrangeWorkspace(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        // Only a scaled desktop with fewer than 960 × 600 logical pixels needs this fallback.
        double scale = Math.Min(1, Math.Min(size.Width / 960, size.Height / 600));
        if (scale != ((DisplayScale.LayoutTransform as ScaleTransform)?.ScaleX ?? 1))
            DisplayScale.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : null;

        double width = size.Width / scale;
        bool twoRows = width < 1350;
        Grid.SetRow(ModeTools, twoRows ? 1 : 0);
        Grid.SetColumn(ModeTools, twoRows ? 0 : 1);
        Grid.SetColumnSpan(ModeTools, twoRows ? 2 : 1);
        Grid.SetRow(GuideTools, Grid.GetRow(ModeTools));
        Grid.SetColumn(GuideTools, Grid.GetColumn(ModeTools));
        Grid.SetColumnSpan(GuideTools, Grid.GetColumnSpan(ModeTools));
        Grid.SetRow(EditTools, twoRows ? 1 : 0);
        Grid.SetColumnSpan(EditTools, twoRows ? 2 : 1);
        Toolbar.RowSpacing = twoRows ? 3 : 0;
        // Reserve space for two lanes even with a second toolbar row.
        var lower = Workspace.RowDefinitions[3];
        lower.MaxHeight = Math.Max(lower.MinHeight, size.Height / scale - (twoRows ? 380 : 348));

        bool compact = width < 1160;
        if (_compact == compact) return;
        _compact = compact;
        // Preserve a custom splitter position.
        if (lower.Height.IsAbsolute && lower.Height.Value == (compact ? 290 : 248))
            lower.Height = new GridLength(compact ? 248 : 290);
        Workspace.Classes.Set("compact", compact);
        Workspace.Margin = compact ? new Thickness(6, 4) : new Thickness(8);
        Panels.ColumnSpacing = compact ? 6 : 8;
        Panels.ColumnDefinitions[1].Width = new GridLength(compact ? 292 : 346);
        Panels.ColumnDefinitions[2].Width = new GridLength(compact ? 1.08 : 1.02, GridUnitType.Star);
        ToMixButton.Content = compact ? "To mix" : "Add to mix";
        SearchBox.PlaceholderText = compact ? "Search" : "Search tunes";
        FilesButton.Content = compact ? "SIDs…" : "Add SIDs…";
        HearButton.Content = compact ? "Hear" : "Hear it";
        BlendTools.ItemSpacing = compact ? 4 : 8;
        EditRows.Spacing = compact ? 2 : 6;
        TuneControls.RowSpacing = compact ? 0 : 2;
        TuneControls.ColumnDefinitions[2].Width = compact ? new GridLength(78) : GridLength.Star;
        ShowSection(_section);
        ShowState();
    }

    private int _section;

    private void SelectSection(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) ShowSection(Grid.GetColumn(button));
    }

    private void ShowSection(int index)
    {
        _section = index;
        Sections.IsVisible = _compact && _document.Selected is not null;
        foreach (Button button in Sections.Children.Cast<Button>())
            button.Classes.Set("accent", Grid.GetColumn(button) == index);
        BlendTools.IsVisible = TuneControls.IsVisible = !_compact || index == 0;
        EffectRows.IsVisible = !_compact || index == 1;
        BeatTools.IsVisible = !_compact || index == 2;
        SoundTools.IsVisible = VoiceRows.IsVisible = !_compact || index == 3;
        Inspector.Offset = default;
    }

    private void ShowSpeed(Clip clip)
    {
        string full = Tempo(clip, clip.Speed);
        SpeedText.Text = _compact && clip.Bpm is double bpm ? $"{bpm * clip.Speed:F1} BPM" : full;
        ToolTip.SetTip(SpeedText, clip.ProtectTempo ? $"{full} · Original tempo protected" : full);
        TempoAssistantButton.Content = clip.ProtectTempo ? "Protected" : "Tempo…";
    }
}
