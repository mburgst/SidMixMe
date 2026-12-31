using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal Task<AudioExportOptions?> ChooseExport(string path)
    {
        Window dialog = PanelWindow("Audio export", 580);
        string primary = Path.GetExtension(path);
        string format = primary.TrimStart('.').ToUpperInvariant();
        var form = new StackPanel { Spacing = 7, Margin = new Thickness(0, 0, 14, 0) };
        var tags = new Grid { ColumnDefinitions = new("Auto,*,Auto,*"), RowDefinitions = new("Auto,Auto"), RowSpacing = 6, ColumnSpacing = 8 };
        TextBox Field(string label, int row, int column, string value = "", int length = 200)
        {
            var box = new TextBox
            {
                Name = "Tag" + label, Text = value, MaxLength = length,
                [Grid.RowProperty] = row, [Grid.ColumnProperty] = column + 1
            };
            tags.Children.Add(new TextBlock
            {
                Text = label, VerticalAlignment = VerticalAlignment.Center,
                [Grid.RowProperty] = row, [Grid.ColumnProperty] = column
            });
            tags.Children.Add(box);
            return box;
        }
        var title = Field("Title", 0, 0, Path.GetFileNameWithoutExtension(path));
        var artist = Field("Artist", 0, 2);
        var album = Field("Album", 1, 0);
        var year = Field("Year", 1, 2, "", 4);
        var cue = new CheckBox { Content = $"CUE for {format}", Name = "WriteCue" };
        var times = new CheckBox { Content = "YouTube chapters (.txt)", Name = "WriteTimes" };
        var saved = _document.Mix.Range?.Within(_document.Player.Plan.Length);
        var range = new CheckBox
        {
            Name = "WriteRange", IsVisible = saved is not null,
            Content = saved is null ? "" : $"Only selected range   {TimelineView.Clock(saved.From, true)} – {TimelineView.Clock(saved.To, true)}"
        };
        MixRange? Selection() => range.IsChecked == true ? saved : null;
        var chapters = new CheckBox { Content = "Use markers", Name = "UseMarkers", IsVisible = _document.Mix.Markers.Count > 0, IsEnabled = false };
        void OfferMarkers() => chapters.IsEnabled = cue.IsChecked == true || times.IsChecked == true;
        cue.IsCheckedChanged += (_, _) => OfferMarkers();
        times.IsCheckedChanged += (_, _) => OfferMarkers();
        var tracks = new CheckBox { Content = "Also write each edited tune as a separate file", Name = "WriteTracks" };
        var report = new CheckBox { Content = "Report (.json)", Name = "WriteReport" };
        ToolTip.SetTip(report, "Master LUFS and true peak before encoding, file sizes and SHA-256 checksums.");
        var normalise = new CheckBox { Content = "Normalise to", Name = "Normalise" };
        var target = new TextBox { Text = "-16", Name = "TargetLufs", Width = 60, MaxLength = 3, IsEnabled = false };
        normalise.IsCheckedChanged += (_, _) => target.IsEnabled = normalise.IsChecked == true;
        var check = new Button { Content = "Check mix…", Name = "CheckMix" };
        var estimate = new TextBlock { FontWeight = FontWeight.SemiBold };
        var storage = new TextBlock { Name = "ExportStorage", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Bad) };
        void Warn(string message)
        {
            (error.Text, error.IsVisible) = (message, true);
        }
        var choices = new Dictionary<AudioFormats, CheckBox>();
        AudioFormats Selected() => choices.Where(p => p.Value.IsEnabled && p.Value.IsChecked == true)
            .Aggregate(AudioFormats.None, (flags, entry) => flags | entry.Key);
        double? available = null, recoveryFree = null;
        double size = 0;
        void Estimate()
        {
            var settings = new AudioExportOptions(Separate: tracks.IsChecked == true, Additional: Selected(), Range: Selection());
            size = settings.TotalMiB(_document.Mix, primary);
            string space = available is double free ? $"   ·   {free:N0} MiB free" : "";
            double duration = Selection() is { } selected ? selected.To - selected.From : _document.Player.Plan.Length;
            estimate.Text = $"{TimelineView.Clock(duration, true)}   ·   staged output ≈{size:N1} MiB{space}";
            string parts = string.Join("  ·  ", settings.Extensions(primary).Select(ext =>
                $"{ext[1..].ToUpperInvariant()} ≈{AudioExportOptions.EstimatedMiB(_document.Mix, ext, settings.Separate, settings.Range):N1} MiB"));
            string budget = recoveryFree.HasValue ? $" ({recoveryFree:N0} MiB free)" : "";
            storage.Text = parts + (AudioQueue.CanRestore
                ? $"\nTemporary recovery PCM in app data up to {settings.RecoveryMiB(_document.Mix, primary):N1} MiB{budget}"
                : "\nRecovery storage unavailable. Export can continue without checkpoints.");
            error.IsVisible = false;
        }
        var formats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22 };
        foreach (var flag in new[] { AudioFormats.Wav, AudioFormats.Flac, AudioFormats.Mp3 })
        {
            string label = flag.ToString().ToUpperInvariant();
            var box = new CheckBox { Content = label, IsChecked = label == format, IsEnabled = label != format, Name = "Export" + flag };
            choices.Add(flag, box);
            box.IsCheckedChanged += (_, _) => Estimate();
            formats.Children.Add(box);
        }
        tracks.IsCheckedChanged += (_, _) => Estimate();
        range.IsCheckedChanged += (_, _) =>
        {
            tracks.IsEnabled = Selection() is null;
            if (!tracks.IsEnabled) tracks.IsChecked = false;
            Estimate();
        };
        Estimate();
        dialog.Opened += async (_, _) =>
        {
            (available, recoveryFree) = await Task.Run(() => (AudioExportOptions.AvailableMiB(path),
                AudioExportOptions.AvailableMiB(AppFolders.Data)));
            if (dialog.IsVisible) Estimate();
        };
        form.Children.Add(formats);
        form.Children.Add(range);
        form.Children.Add(tags);
        form.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { cue, times, chapters } });
        form.Children.Add(new WrapPanel { Children = { tracks, report } });
        form.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, Children =
            {
                normalise, target,
                new TextBlock { Text = "LUFS  ·  max −1 dBTP", VerticalAlignment = VerticalAlignment.Center }, check
            }
        });
        form.Children.Add(new TextBlock
        {
            Text = "Check mix reviews the project and measures exact stereo levels. Export runs a quick project check. The peak ceiling may limit a boost. Separate tunes keep cuts, effects and fades. Extra files never overwrite existing ones.",
            TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft), FontSize = 12
        });
        year.TextChanged += (_, _) => error.IsVisible = false;
        target.TextChanged += (_, _) => error.IsVisible = false;
        var start = new Button { Content = "Export", Classes = { "accent" }, IsDefault = true };
        async void Choose(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            string date = year.Text?.Trim() ?? "";
            if (date.Length > 0 && (date.Length != 4 || !date.All(char.IsAsciiDigit)))
            {
                Warn("Use four digits for the year or leave it empty.");
                year.Focus();
                return;
            }
            double? level = null;
            if (normalise.IsChecked == true)
            {
                if (!int.TryParse(target.Text, out int number) || number is < -35 or > -8)
                {
                    Warn("Use a whole number from -35 to -8 LUFS.");
                    target.Focus();
                    return;
                }
                level = number;
            }
            bool full = sender == check;
            if (!full && available < size + 1)
            {
                Warn("Insufficient disk space. Choose fewer formats or a different drive.");
                return;
            }
            var metadata = new AudioTags(title.Text?.Trim() ?? "", artist.Text?.Trim() ?? "", album.Text?.Trim() ?? "", date);
            var options = new AudioExportOptions(metadata, cue.IsChecked == true, times.IsChecked == true, tracks.IsChecked == true, Selected(), level,
                Selection(), chapters.IsVisible && chapters.IsEnabled && chapters.IsChecked == true, report.IsChecked == true);
            if (full && !await ReviewExport(path, options, dialog)) return;
            if (dialog.IsVisible) dialog.Close(options);
        }
        check.Click += Choose;
        start.Click += Choose;
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                estimate, storage, new ScrollViewer { Content = form, MaxHeight = Math.Min(385, ClientSize.Height - 225) },
                error, DialogButtons(dialog, "Cancel", start)
            }
        };
        return dialog.ShowDialog<AudioExportOptions?>(this);
    }
}
