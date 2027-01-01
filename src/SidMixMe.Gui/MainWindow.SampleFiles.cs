using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private static readonly FilePickerFileType SampleArchive = new("DJ sample library, 7z") { Patterns = ["*.7z"] };

    private static async Task<string?> SampleFolder(Window owner)
    {
        var picked = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = "Choose a folder and its subfolders" });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> SampleProjects(Window owner, SampleUsage usage, LibrarySample sample)
    {
        var dialog = PanelWindow("Sample projects", 560);
        var projects = usage.Projects(sample);
        var matches = projects?.OrderByDescending(p => p.Value).Select(p => $"{p.Value} ×   {p.Key}").ToArray() ?? [];
        var search = new Button { Content = "Search folder…" };
        search.Click += async (_, _) =>
        {
            if (await SampleFolder(dialog) is { } folder && dialog.IsVisible) dialog.Close(folder);
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { Text = sample.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
                    $"{usage.Count(sample)} uses in {matches.Length} projects. Includes the open mix, recent projects and saved variants. Search a folder to include more .sidmix files." },
                new ListBox { Height = 162, Name = "SampleUseList", ItemsSource = matches },
                new TextBlock { IsVisible = usage.Unreadable != 0, Text = $"Skipped {usage.Unreadable} unavailable or invalid projects." },
                DialogButtons(dialog, "Close", search)
            }
        };
        return await dialog.ShowDialog<string?>(owner);
    }

    private async Task<(LibrarySample[] New, string Message)> SampleArchiveAction(Window owner, bool import, CancellationToken token)
    {
        if (import)
        {
            var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = "Import DJ sample library", FileTypeFilter = [SampleArchive] });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is not string path) return ([], "Import cancelled.");
            var ids = _settings.Samples.Select(e => e.Id).ToHashSet();
            var added = await Task.Run(() => ProjectPackage.ImportSamples(path,
                Path.Combine(AppFolders.Data, "sample-sources"), ids, token), token);
            return (added, $"Imported {added.Length} samples. Existing bookmarks kept.");
        }
        var entries = _settings.Samples.ToArray();
        if (entries.Length == 0) return ([], "Save a voice first.");
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export all bookmarks and original SID files", SuggestedFileName = "DJ samples.7z",
            DefaultExtension = "7z", FileTypeChoices = [SampleArchive]
        });
        if (file?.TryGetLocalPath() is not string destination) return ([], "Export cancelled.");
        if (!ProjectPackage.IsPackage(destination))
        {
            destination += ProjectPackage.Ending;
            if (File.Exists(destination)) throw new IOException("That archive already exists. Choose the .7z filename explicitly.");
        }
        await Task.Run(() => ProjectPackage.ExportSamples(destination, entries, token), token);
        return ([], $"Packed {entries.Length} samples and their SID files.");
    }
}
