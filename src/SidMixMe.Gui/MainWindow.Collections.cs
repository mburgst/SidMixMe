using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private int BrowserSong(string file) => TuneList.SelectedItem is TuneItem { FixedSong: int song } row && row.File == file
        ? song : _settings.Songs.GetValueOrDefault(file);

    private bool AvailableName(string name) => name.Length is > 0 and <= 48 &&
        !_settings.Collections.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private async void Collections(TuneItem? row, int song = 0)
    {
        SongCard? card = null;
        string? identity = null;
        if (row is not null)
        {
            try
            {
                byte[] data = StemService.ReadSid(row.File);
                var sid = SidFile.Parse(data);
                identity = MixFile.Md5Of(data);
                _settings.Catalogue.Observe(row.File, identity);
                if (song <= 0) song = row.Song > 0 ? row.Song : sid.StartSong;
                card = _settings.Card(row.File, song) ?? new(song, sid.StartSong);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            { Say(e.Message); }
        }
        var dialog = PanelWindow("Collections", 585);
        static StackPanel Row(params Control[] controls)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var control in controls) panel.Children.Add(control);
            return panel;
        }
        var list = new ComboBox { Name = "CrateList", Width = 342, PlaceholderText = "Choose a crate or smart playlist" };
        var name = new TextBox { Name = "CrateName", Width = 342, MaxLength = 48, PlaceholderText = "New crate name" };
        var create = new Button { Content = "Create" };
        var remove = new Button { Content = "Delete" };
        var open = new Button { Content = "Open" };
        var batch = new Button { Content = "Browse & mix…" };
        var portable = new Button { Content = "Library…", Name = "PortableLibrary" };
        var member = new CheckBox { Content = "Include this song in the selected crate", Name = "CrateMember" };
        var stars = new ComboBox { Name = "CardRating", Width = 150,
            ItemsSource = new[] { "No rating", "★", "★★", "★★★", "★★★★", "★★★★★" }, SelectedIndex = card?.Stars ?? 0 };
        var tags = new TextBox { Name = "CardTags", PlaceholderText = "Tags, separated by commas", Width = 360,
            MaxLength = 4096, Text = card?.Tags };
        var notes = new TextBox { Name = "CardNotes", PlaceholderText = "Personal notes", Text = card?.Notes,
            AcceptsReturn = true, Height = 68, MaxLength = 16384, TextWrapping = TextWrapping.Wrap };
        var save = new Button { Content = "Save song", IsEnabled = card is not null };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 32 };
        var chosen = new HashSet<string>(card?.Crates ?? [], StringComparer.OrdinalIgnoreCase);
        Crate? deleting = null;
        bool loading = false;
        void Select()
        {
            loading = true;
            deleting = null;
            var crate = list.SelectedItem as Crate;
            batch.IsEnabled = remove.IsEnabled = open.IsEnabled = crate is not null;
            member.IsEnabled = card is not null && crate is { Rule: null };
            member.IsChecked = member.IsEnabled && chosen.Contains(crate!.Name);
            status.Text = _settings.LibraryMessage ?? (crate?.Rule is { } rule
                ? $"Live filter · {crate.Query} {rule.Composer} {rule.Minimum}–{rule.Maximum} BPM {rule.Key} {rule.Tag} · {rule.Rating}+ stars{(rule.Unused ? " · unused" : "")}"
                : "Open a crate to browse its songs. Name a filter in Tune filters to create a smart playlist.");
            loading = false;
        }
        void Reload(Crate? current = null)
        {
            list.ItemsSource = _settings.Collections.ToArray();
            list.SelectedItem = current ?? _settings.Collections.FirstOrDefault(c => c.Name == _settings.Library.Crate)
                ?? _settings.Collections.FirstOrDefault();
            Select();
        }
        void Store()
        {
            if (card is not null && row is not null)
            {
                var latest = _settings.Card(row.File, song) ?? card;
                _settings.UpdateCard(row.File, latest with { Stars = Math.Max(0, stars.SelectedIndex),
                    Tags = tags.Text?.Trim() ?? "", Notes = notes.Text?.Trim() ?? "", Crates = [.. chosen] }, identity);
            }
            _settings.Save();
            if (_settings.LibraryMessage is { } message) Say(message);
        }
        list.SelectionChanged += (_, _) => Select();
        member.IsCheckedChanged += (_, _) =>
        {
            if (loading || list.SelectedItem is not Crate { Rule: null } crate) return;
            if (member.IsChecked == true) chosen.Add(crate.Name); else chosen.Remove(crate.Name);
        };
        create.Click += (_, _) =>
        {
            string title = name.Text?.Trim() ?? "";
            if (!AvailableName(title)) { status.Text = "Choose a new name (up to 48 characters)."; return; }
            var crate = new Crate(title);
            _settings.Collections.Add(crate);
            _settings.Save();
            name.Text = "";
            Reload(crate);
            if (card is not null) member.IsChecked = true;
            status.Text = _settings.LibraryMessage ?? "Created. Save song to keep your membership and rating changes.";
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedItem is not Crate crate) return;
            if (deleting != crate)
            {
                deleting = crate;
                status.Text = $"Press Delete again to remove “{crate.Name}”. SID files and ratings are kept.";
                return;
            }
            _settings.RemoveCrate(crate);
            chosen.Remove(crate.Name);
            _settings.Save();
            Reload();
            Search();
        };
        void Open(bool mix)
        {
            if (list.SelectedItem is not Crate crate) return;
            Store();
            _settings.CrateSource = row?.File;
            _settings.Library = crate.Rule ?? new LibraryCriteria(View: 3, Crate: crate.Name);
            SearchBox.Text = crate.Query;
            dialog.Close();
            Search();
            if (mix) BrowseBatch(true);
        }
        open.Click += (_, _) => Open(false);
        batch.Click += (_, _) => Open(true);
        portable.Click += (_, _) => { dialog.Close(); ShowPersonalLibrary(); };
        save.Click += (_, _) => { Store(); dialog.Close(); Search(); };
        Reload();
        string last = card?.LastUsed?.ToLocalTime().ToString("g") ?? "never";
        var details = new StackPanel
        {
            IsVisible = card is not null, Spacing = 8,
            Children =
            {
                new Separator(),
                new TextBlock { Text = $"{row?.Title} · song {song}", FontWeight = FontWeight.Bold,
                    TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = $"Added {card?.Uses ?? 0} times · last used {last}" },
                member, Row(stars, tags), notes
            }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(15), Spacing = 9,
            Children = { Row(list, open, remove), Row(name, create), status, details, DialogButtons(dialog, "Close", portable, batch, save) }
        } };
        await dialog.ShowDialog(this);
    }
}
