using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed record SavedWorkspace(string Name, double LowerHeight, int Section, NavigatorMode Navigator, string[] Favourites)
{
    public override string ToString() => Name;
}

internal sealed partial class Settings
{
    public bool Guided { get; set; }
    public List<SavedWorkspace> Workspaces { get; set; } = [];
}

internal sealed partial class MainWindow
{
    private void WireWorkspace()
    {
        _settings.Workspaces = [.. (_settings.Workspaces ?? []).Where(w => w is { Section: >= 0 and <= 3,
            LowerHeight: >= 180 and <= 8192, Favourites: not null } && !string.IsNullOrWhiteSpace(w.Name) && Enum.IsDefined(w.Navigator))];
        _settings.FavouriteCommands ??= [];
        GuideStart.Click += (_, _) => ShowWorkspace();
        GuideMode.Click += (_, _) => ShowWorkspace();
        GuideNext.Click += (_, _) =>
        {
            if (_document.Mix.Clips.Count > 0) _ = Export();
            else if (_document.Mix.Setlist.Count == 0) _ = PickSids();
            else _ = MakeMix();
        };
        GuideListen.Click += (_, _) => ShowTransitions();
    }

    private void ShowGuide()
    {
        bool enabled = _settings.Guided;
        GuideTools.IsVisible = enabled;
        ModeTools.IsVisible = !enabled;
        GuideStart.IsVisible = !enabled;
        if (!enabled) return;
        bool timeline = _document.Mix.Clips.Count > 0;
        int n = _document.Mix.Setlist.Count;
        GuideListen.IsVisible = _document.Mix.Decks.Skip(1).Any();
        GuideNext.IsEnabled = _export == null;
        GuideNext.Content = timeline ? "4  Export…" : n == 0 ? "1  Add SIDs…" : "2  Make mix";
        GuideHint.Text = timeline ? "Press Space to listen" : n == 0 ? "Start a setlist" :
            n == 1 ? "Add a second tune for a blend" : "Drag tunes to change their order";
        if (!timeline)
        {
            WelcomeTitle.Text = n == 0 ? "Start your first mix" : $"{n} in your setlist";
            WelcomeHint.Text = n == 0 ? "Add SID files or double-click tunes in the browser. Choose a preset under Guided." :
                "Arrange your tunes, then choose Make mix. You can listen before exporting.";
            QuickMixButton.IsVisible = false;
        }
    }

    private void FavouriteShortcut(int slot)
    {
        if (_document.IsEditing) return;
        string? command = _settings.FavouriteCommands.ElementAtOrDefault(slot);
        var action = command == null ? null : Commands().FirstOrDefault(c => c.Name == command);
        if (action is null) { Say("Star commands in Ctrl+K to assign the first six shortcuts."); return; }
        if (action.Reason != null) Say(action.Reason);
        else action.Run();
    }

    internal async void ShowWorkspace()
    {
        if (_document.IsEditing) { Say("Finish the current edit first."); return; }
        var dialog = PanelWindow("Workspace", 624);
        static TextBlock Text(string text, string colour = Colours.Text) => new()
        {
            Text = text, Foreground = Brush.Parse(colour), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        static StackPanel Row(params Control[] controls)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var item in controls) line.Children.Add(item);
            return line;
        }
        var mode = new ComboBox { Name = "WorkspaceMode", Width = 155,
            ItemsSource = new[] { "Guided", "Expert" }, SelectedIndex = _settings.Guided ? 0 : 1 };
        var preset = new ComboBox { Name = "WorkspacePreset", Width = 240,
            ItemsSource = new[] { "Keep current mix settings", "Gentle · Original tempo", "Club · Voice swaps", "Creative · More samples" },
            SelectedIndex = 0 };
        var guide = Text("", Colours.Soft);
        var summary = Text("", Colours.Soft);
        void Explain()
        {
            guide.Text = mode.SelectedIndex == 0 ?
                "Follow the numbered steps from Add SIDs to Export. Press F6 to restore all curve and loop tools." :
                "All editing tools are available. Adjust the divider, choose an inspector tab and right-click the navigator to change its view.";
            summary.Text = preset.SelectedIndex switch
            {
                1 => "Glide with 4-bar transitions and a 6% automatic tempo limit. Tunes keep their own base BPM.",
                2 => "DJ Mix with 8-bar transitions, voice swaps, bass exchange and a 10% limit.",
                3 => "DJ Mix with 16-bar transitions, creative inserts and a 15% limit.",
                _ => "Changing the workspace alone leaves the project and its mix settings unchanged."
            };
        }
        mode.SelectionChanged += (_, _) => Explain();
        preset.SelectionChanged += (_, _) => Explain();
        Explain();

        var names = new ComboBox { Name = "SavedLayouts", Width = 240 };
        var title = new TextBox { Name = "LayoutName", PlaceholderText = "Name this layout", Width = 215, MaxLength = 48 };
        var save = new Button { Content = "Save current layout" };
        var load = new Button { Content = "Load" };
        var remove = new Button { Content = "Remove" };
        var status = Text("", Colours.Warning);
        var saved = _settings.Workspaces.ToList();
        var stars = _settings.FavouriteCommands.ToArray();
        SavedWorkspace? layout = null;
        void Populate(SavedWorkspace? selected)
        {
            names.ItemsSource = saved.ToArray();
            names.SelectedItem = selected ?? saved.FirstOrDefault();
            load.IsEnabled = remove.IsEnabled = names.SelectedItem != null;
        }
        Populate(null);
        save.Click += (_, _) =>
        {
            string key = title.Text?.Trim() ?? "";
            if (key.Length == 0 || saved.Any(w => w.Name.Equals(key, StringComparison.OrdinalIgnoreCase)))
            { status.Text = "Choose a new layout name."; return; }
            var item = new SavedWorkspace(key, Workspace.RowDefinitions[3].ActualHeight, _section,
                Navigator.CurrentMode, _settings.FavouriteCommands.ToArray());
            saved.Add(item);
            Populate(item);
            title.Text = "";
            status.Text = "Layout added. Choose Apply to keep it.";
        };
        load.Click += (_, _) =>
        {
            if (names.SelectedItem is not SavedWorkspace next) return;
            layout = next;
            mode.SelectedIndex = 1;
            status.Text = $"Apply to restore {layout.Name}, including its command shortcuts.";
        };
        remove.Click += (_, _) =>
        {
            if (names.SelectedItem is not SavedWorkspace item) return;
            saved.Remove(item);
            if (layout == item) layout = null;
            Populate(null);
            status.Text = "Choose Apply to keep this change.";
        };
        var apply = new Button { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        apply.Click += (_, _) =>
        {
            _settings.Workspaces = saved;
            _settings.Guided = mode.SelectedIndex == 0;
            if (layout != null)
            {
                var lower = Workspace.RowDefinitions[3];
                lower.Height = new GridLength(Math.Clamp(layout.LowerHeight, lower.MinHeight, lower.MaxHeight));
                ShowSection(layout.Section);
                Navigator.Switch(layout.Navigator);
                _settings.FavouriteCommands = [.. layout.Favourites];
            }
            if (_settings.Guided) MoveMode.IsChecked = true;
            if (preset.SelectedIndex > 0)
            {
                bool gentle = preset.SelectedIndex == 1, creative = preset.SelectedIndex == 3;
                _document.SetOptions(_document.Options with
                {
                    DjMix = !gentle, MedianTempo = false, LevelVolumes = true, SmartTransitions = true,
                    SwapBass = true, Bars = gentle ? 4 : creative ? 16 : 8, MaxTempoPercent = gentle ? 6 : creative ? 15 : 10,
                    Mode = gentle ? DjMode.Classic : creative ? DjMode.Creative : DjMode.Club,
                    Intensity = creative ? SampleIntensity.Creative : SampleIntensity.Balanced
                });
            }
            _settings.Save();
            ShowState();
            dialog.Close();
            if (preset.SelectedIndex > 0) Say("Preset selected. Make or update the mix to apply it to the timeline.");
        };
        var shortcuts = stars.Length == 0 ? "Star commands in Ctrl+K. The first six receive Ctrl+Shift+F5 through F10." :
            string.Join("    ·    ", stars.Take(6).Select((c, i) => $"Ctrl+Shift+F{i + 5}   {c}"));
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Spacing = 9, Margin = new Thickness(16), Children =
            {
                Row(Text("Workspace"), mode, Text("Preset"), preset), guide, summary,
                new Separator(), Text("Expert layouts", Colours.Accent),
                Row(title, save), Row(names, load, remove), status,
                Text("Favourite shortcuts", Colours.Accent), Text(shortcuts, Colours.Soft),
                DialogButtons(dialog, "Cancel", apply)
            }
        }};
        await dialog.ShowDialog(this);
    }
}
