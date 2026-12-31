using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void ToggleFavourite(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TuneItem tune }) return;
        if (!_settings.Favourites.Remove(tune.File)) _settings.Favourites.Insert(0, tune.File);
        if (_settings.Library.View == 1) Search();
        else ShowFacts([tune]);
        e.Handled = true;
    }

    private void ChooseSong(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TuneItem tune }) PickSong(tune);
        e.Handled = true;
    }

    private async void PickSong(TuneItem tune)
    {
        SidFile sid;
        try { sid = SidFile.Parse(StemService.ReadSid(tune.File)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say(ex.Message);
            return;
        }
        TuneList.SelectedItem = tune;
        Window dialog = PanelWindow("Choose a subtune", 400);
        var song = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = Enumerable.Range(1, sid.Songs).Select(i => $"Song {i} of {sid.Songs}" + (i == sid.StartSong ? " (default)" : "")).ToArray(),
            SelectedIndex = (tune.Song > 0 && tune.Song <= sid.Songs ? tune.Song : sid.StartSong) - 1
        };
        var use = new Button { Content = "Use song", IsDefault = true };
        var play = new Button { Content = "Listen" };
        var card = new Button { Content = "Crates, rating and notes…", Name = "SongCard" };
        card.Click += (_, _) => { dialog.Close(); Collections(tune, song.SelectedIndex + 1); };
        play.Click += (_, _) => _document.Audition(tune.File, song.SelectedIndex + 1);
        use.Click += (_, _) =>
        {
            int number = song.SelectedIndex + 1;
            _settings.Songs[tune.File] = number;
            _document.Facts.Want(tune.File, number);
            ShowFacts([tune]);
            if (_settings.Library.HasMusic) Search();
            dialog.Close();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                new TextBlock { Text = tune.Title, TextWrapping = TextWrapping.Wrap },
                song, card, DialogButtons(dialog, "Cancel", play, use)
            }
        };
        await dialog.ShowDialog(this);
    }

    private async void ShowFilters()
    {
        LibraryCriteria current = _settings.Library;
        Window dialog = PanelWindow("Tune filters", 488);
        var view = new ComboBox
        {
            ItemsSource = new[] { "All tunes", "Favourites", "Recently heard" },
            SelectedIndex = current.View is 1 or 2 ? current.View : 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var composer = new TextBox { PlaceholderText = "Composer", Text = current.Composer };
        var key = new TextBox { PlaceholderText = "Key, e.g. Am", Text = current.Key };
        var tag = new TextBox { Name = "FilterTag", PlaceholderText = "Tag", Text = current.Tag, Width = 140 };
        var stars = new TextBox { Name = "FilterStars", PlaceholderText = "Min stars", Width = 96,
            Text = current.Rating > 0 ? current.Rating.ToString() : "" };
        var unused = new CheckBox { Content = "Never used", Name = "NeverUsed", IsChecked = current.Unused };
        var crates = new Button { Content = "Collections…", Name = "OpenCollections" };
        crates.Click += (_, _) => { dialog.Close(); Collections(TuneList.SelectedItem as TuneItem); };
        var batch = new Button { Content = "Browse & mix…", Name = "BrowseBatch" };
        var smart = new TextBox { Name = "SmartName", PlaceholderText = "Optional name for a smart playlist" };
        var min = new TextBox { PlaceholderText = "Min BPM", Text = current.Minimum?.ToString(), Width = 130 };
        var max = new TextBox { PlaceholderText = "Max BPM", Text = current.Maximum?.ToString(), Width = 130 };
        var note = new TextBlock
        {
            Text = "Tempo and key use analysed songs. Choose Analyse more for another 200 matches, or Folders → Analyse library for a complete scan.",
            TextWrapping = TextWrapping.Wrap
        };
        var reset = new Button { Content = "Reset" };
        var apply = new Button { Content = "Apply", IsDefault = true };
        void Set(LibraryCriteria value)
        {
            _settings.Library = value;
            dialog.Close();
            Search();
        }
        reset.Click += (_, _) => Set(new());
        static int? Number(TextBox field) => string.IsNullOrWhiteSpace(field.Text) ? null
            : int.TryParse(field.Text, out int n) ? n : -1;
        void Apply(bool browse)
        {
            int? lo = Number(min), hi = Number(max);
            if (lo is < 1 or > 999 || hi is < 1 or > 999 || lo > hi)
            {
                note.Text = "Use whole BPM values from 1 to 999, minimum first.";
                return;
            }
            int rating = Number(stars) ?? 0;
            if (rating is < 0 or > 5) { note.Text = "Choose 1 to 5 stars or leave blank."; return; }
            var rule = new LibraryCriteria(view.SelectedIndex, composer.Text?.Trim() ?? "", lo, hi,
                key.Text?.Trim() ?? "", rating, tag.Text?.Trim() ?? "", unused.IsChecked == true);
            string title = smart.Text?.Trim() ?? "";
            if (title.Length > 0)
            {
                if (!AvailableName(title)) { note.Text = "Enter a new name (up to 48 characters)."; return; }
                _settings.Collections.Add(new Crate(title, rule, SearchBox.Text ?? ""));
                _settings.Save();
            }
            Set(rule);
            if (browse) BrowseBatch(true);
        }
        apply.Click += (_, _) => Apply(false);
        batch.Click += (_, _) => Apply(true);
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 10,
                Children =
                {
                    view, composer,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { min, max } },
                    key, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { tag, stars, unused } },
                    smart, note,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { crates, batch } },
                    DialogButtons(dialog, "Cancel", apply, reset)
                }
            }
        };
        await dialog.ShowDialog(this);
    }
}
