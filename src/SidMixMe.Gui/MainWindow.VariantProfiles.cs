using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async Task<bool> EditVariantProfile(Window owner, MixVariant variant, string fallback)
    {
        Window dialog = PanelWindow("Variant export profile", 610);
        var profile = variant.Profile ?? new VariantProfile(fallback, new());
        var options = profile.Options;
        var tags = options.Tags ?? new AudioTags(variant.Name);
        var fields = new Grid { ColumnDefinitions = new("Auto,*,Auto,*"), RowDefinitions = new("Auto,Auto"), RowSpacing = 6, ColumnSpacing = 8 };
        TextBox Field(string caption, int row, int column, string value)
        {
            var box = new TextBox
            {
                Name = "Variant" + caption, Text = value, MaxLength = caption == "Year" ? 4 : 200,
                [Grid.RowProperty] = row, [Grid.ColumnProperty] = column + 1
            };
            fields.Children.Add(new TextBlock
            {
                Text = caption, VerticalAlignment = VerticalAlignment.Center,
                [Grid.RowProperty] = row, [Grid.ColumnProperty] = column
            });
            fields.Children.Add(box);
            return box;
        }
        var title = Field("Title", 0, 0, tags.Title);
        var artist = Field("Artist", 0, 2, tags.Artist);
        var album = Field("Album", 1, 0, tags.Album);
        var year = Field("Year", 1, 2, tags.Year);
        CheckBox Check(string label, string key, bool value) =>
            new() { Content = label, Name = "Variant" + key, IsChecked = value };
        var extensions = options.Extensions(profile.Primary).ToArray();
        var wav = Check("WAV", "Wav", extensions.Contains(".wav"));
        var flac = Check("FLAC", "Flac", extensions.Contains(".flac"));
        var mp3 = Check("MP3", "Mp3", extensions.Contains(".mp3"));
        var cue = Check("CUE", "Cue", options.Cue);
        var tracks = Check("Tracklist (.txt)", "Tracks", options.Tracklist);
        var chapters = Check("Use markers", "Markers", options.MarkerChapters);
        var report = Check("Report (.json)", "Report", options.Report);
        var normalize = Check("Normalize to", "Normalize", options.TargetLufs.HasValue);
        var level = new TextBox { Name = "VariantLufs", Text = (options.TargetLufs ?? -16).ToString("0"),
            Width = 60, MaxLength = 3, IsEnabled = normalize.IsChecked == true };
        normalize.IsCheckedChanged += (_, _) => level.IsEnabled = normalize.IsChecked == true;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 32,
            Text = "CUE uses the first selected format. You can choose a destination for each variant at export." };
        var save = new Button { Content = "Save profile" };
        var clear = new Button { Content = "Remove profile", IsEnabled = variant.Profile != null };
        void Store(VariantProfile? value)
        {
            var all = _document.Mix.Variants;
            int index = all?.IndexOf(variant) ?? -1;
            if (all is null || index < 0)
            { dialog.Close(); return; }
            if (value != variant.Profile)
                _document.Edit(() => all[index] = variant with { Profile = value }, "Change variant export profile");
            dialog.Close(true);
        }
        clear.Click += (_, _) => Store(null);
        save.Click += (_, _) =>
        {
            AudioFormats formats = (wav.IsChecked == true ? AudioFormats.Wav : 0) |
                (flac.IsChecked == true ? AudioFormats.Flac : 0) | (mp3.IsChecked == true ? AudioFormats.Mp3 : 0);
            if (formats == 0) { status.Text = "Select at least one audio format."; return; }
            double? target = null;
            if (normalize.IsChecked == true)
            {
                if (!int.TryParse(level.Text, out int number)) { status.Text = "Use a whole number from -35 to -8 LUFS."; return; }
                target = number;
            }
            var (primary, flag) = formats.HasFlag(AudioFormats.Wav) ? (".wav", AudioFormats.Wav) :
                formats.HasFlag(AudioFormats.Flac) ? (".flac", AudioFormats.Flac) : (".mp3", AudioFormats.Mp3);
            static string Value(TextBox field) => field.Text?.Trim() ?? "";
            var result = new VariantProfile(primary, new(new(Value(title), Value(artist), Value(album), Value(year)),
                cue.IsChecked == true, tracks.IsChecked == true, Additional: formats & ~flag, TargetLufs: target,
                MarkerChapters: chapters.IsChecked == true, Report: report.IsChecked == true));
            try { result.Validate(); }
            catch (InvalidDataException ex) { status.Text = ex.Message; return; }
            Store(result);
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 9, Children =
            {
                new TextBlock { Text = $"Export settings for {variant.Name}", TextTrimming = TextTrimming.CharacterEllipsis },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 15, Children = { wav, flac, mp3 } },
                fields,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { cue, tracks, chapters, report } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                    { normalize, level, new TextBlock { Text = "LUFS   ·   max −1 dBTP", VerticalAlignment = VerticalAlignment.Center } } },
                status, DialogButtons(dialog, "Cancel", clear, save)
            }
        }};
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task<bool> ReviewVariants(Window owner, MixVariant[] chosen, string fallback)
    {
        Window dialog = PanelWindow("Review variant exports", 716);
        var queue = AudioQueue;
        var folder = new Button { Content = "Folder for all…" };
        var file = new Button { Content = "Change file…", IsEnabled = false };
        var recheck = new Button { Content = "Recheck", IsEnabled = false };
        var submit = new Button { Content = "Queue all", IsEnabled = false };
        var list = new ListBox { Name = "VariantBatch", Height = 122, ItemsSource = chosen, SelectedIndex = 0 };
        var detail = new TextBlock { Name = "VariantOutputs", TextWrapping = TextWrapping.Wrap };
        var summary = new TextBlock { Name = "VariantSummary", TextWrapping = TextWrapping.Wrap,
            Text = "Choose a folder for all variants. Then you can change individual filenames and folders." };
        var status = new TextBlock { Name = "VariantIssues", TextWrapping = TextWrapping.Wrap,
            Text = "Existing and queued files are kept. Conflicts receive numbered filenames for review." };
        VariantDestination[]? destinations = null;
        VariantBatch? batch = null;
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        dialog.Closed += (_, _) => lifetime.Cancel();
        void Selected()
        {
            int index = list.SelectedIndex;
            file.IsEnabled = folder.IsEnabled && destinations != null && index >= 0;
            if (index < 0) { detail.Text = ""; return; }
            var profile = chosen[index].Profile ?? new VariantProfile(fallback, new());
            var options = profile.Options;
            string level = options.TargetLufs is double target ? $"{target:0} LUFS" : "Original level";
            string tags = options.Tags is { } tag ? string.Join(" · ", new[] { tag.Title, tag.Artist, tag.Album, tag.Year }
                .Where(value => !string.IsNullOrWhiteSpace(value))) : "No tags";
            if (batch is null)
            {
                detail.Text = $"{profile.Formats}   ·   {level}" + (options.Cue ? "   ·   CUE" : "") +
                    (options.Tracklist ? "   ·   Tracklist" : "") + (options.Report ? "   ·   Report" : "") + $"\n{tags}";
                return;
            }
            var item = batch.Items[index];
            string names = string.Join("   ·   ", item.Outputs.Select(Path.GetFileName));
            detail.Text = $"{Path.GetDirectoryName(item.Path)}\n{names}\n{level}   ·   {tags}   ·   ≈{TimelineView.Clock(item.Seconds, false)}";
        }
        list.SelectionChanged += (_, _) => Selected();
        Selected();
        async Task Review()
        {
            if (destinations is not { } targets) return;
            int index = Math.Max(0, list.SelectedIndex);
            batch = null;
            folder.IsEnabled = recheck.IsEnabled = file.IsEnabled = submit.IsEnabled = false;
            summary.Text = "Checking sources, formats, space and filenames…";
            status.Text = detail.Text = "";
            try
            {
                var result = await Task.Run(() => queue.PlanVariants(targets, token), token);
                if (token.IsCancellationRequested) return;
                batch = result;
                list.ItemsSource = result.Items;
                list.SelectedIndex = index;
                string basis = result.Measured ? "recent exports" : "real time per pass";
                summary.Text = $"{result.Items.Length} exports   ·   {result.SizeMiB:N1} MiB   ·   ≈{TimelineView.Clock(result.Seconds, false)} ({basis})\n" +
                    string.Join("\n", result.Volumes);
                status.Text = $"{result.Conflicts} filename conflicts resolved (↳). No files will be overwritten." +
                    (result.Issues.Length > 0 ? "\n" + string.Join("\n", result.Issues) : "");
                submit.IsEnabled = result.Issues.Length == 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                ArgumentException or InvalidOperationException or NotSupportedException)
            { summary.Text = "Check failed."; status.Text = ex.Message; }
            finally
            {
                folder.IsEnabled = recheck.IsEnabled = true;
                Selected();
            }
        }
        recheck.Click += async (_, _) => await Review();
        folder.Click += async (_, _) =>
        {
            try
            {
                var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose a folder for all exports" });
                if (token.IsCancellationRequested || picked.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
                destinations = [.. chosen.Select(v => VariantDestination.InFolder(v, path, fallback))];
                await Review();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { status.Text = ex.Message; }
        };
        file.Click += async (_, _) =>
        {
            int index = list.SelectedIndex;
            if (index < 0 || destinations is null) return;
            var target = destinations[index];
            string ending = target.Profile.Primary;
            try
            {
                var picked = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = $"Choose an unused filename for {target.Variant.Name}", DefaultExtension = ending[1..],
                    SuggestedFileName = Path.GetFileName(batch?.Items[index].Path ?? target.Path), ShowOverwritePrompt = false,
                    FileTypeChoices = [ExportFiles.First(e => e.Ending == ending).Type]
                });
                if (token.IsCancellationRequested || picked?.TryGetLocalPath() is not string path) return;
                if (!Path.HasExtension(path)) path += ending;
                destinations[index] = target with { Path = path };
                await Review();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { status.Text = ex.Message; }
        };
        submit.Click += (_, _) =>
        {
            if (batch is null) return;
            submit.IsEnabled = false;
            try
            {
                foreach (var job in queue.QueueVariants(batch)) NotifyExport(job);
                dialog.Close(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            { status.Text = $"{ex.Message} Press Recheck to review the batch."; }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { folder, file, recheck } },
                list, new ScrollViewer { Content = detail, Height = 72 }, new ScrollViewer { Content = summary, Height = 66 },
                new ScrollViewer { Content = status, Height = 58 }, DialogButtons(dialog, "Cancel", submit)
            }
        }};
        return await dialog.ShowDialog<bool>(owner);
    }
}
