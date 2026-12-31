using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SidMixMe.Mixing;
using System.Text.Json;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private CancellationTokenSource? _reconnecting;

    internal static Dictionary<string, string> FindPersonalFiles(CardIndex index, IEnumerable<string> folders,
        bool full, CancellationToken token)
    {
        Dictionary<string, string> paths = new(index.Files.KeyComparer);
        var needed = index.Records.Keys.Where(k => !k.StartsWith(':')).ToHashSet();
        foreach (var file in index.Files.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (MixFile.Md5Of(file) is not { } id) continue;
            paths[file] = id;
            needed.Remove(id);
        }
        if (!full && needed.Count == 0) return paths;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (string folder in folders.Distinct(index.Files.KeyComparer))
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.sid", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (index.Files.ContainsKey(file)) continue;
                    if (MixFile.Md5Of(file) is { } id && index.Records.ContainsKey(id)) paths[file] = id;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return paths;
    }

    private async void ReconnectIfNeeded(bool full = false, TextBlock? status = null)
    {
        _reconnecting?.Cancel();
        var index = _settings.Catalogue.Snapshot();
        if (index.Records.IsEmpty)
        {
            if (status != null) status.Text = "No personal songs to reconnect yet.";
            return;
        }
        using var cts = _reconnecting = new();
        string[] roots = [.. _settings.Folders, .. _settings.HvscFolder is { } hvsc ? new[] { hvsc } : Array.Empty<string>()];
        try
        {
            if (status != null) status.Text = "Looking for matching SIDs in your folders…";
            var found = await Task.Run(() => FindPersonalFiles(index, roots, full, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || _closing) return;
            foreach (var (file, id) in found) _settings.Catalogue.Observe(file, id);
            _settings.SaveLibrary();
            int copies = found.Values.Count(index.Records.ContainsKey);
            int unique = found.Values.Where(index.Records.ContainsKey).Distinct().Count();
            string message = $"{unique} linked SIDs · {copies - unique} extra copies · {index.Records.Count - unique} still unlinked.";
            if (status != null) status.Text = _settings.LibraryMessage ?? message;
            if (full || _settings.Library.HasCards || _settings.BrowserOrder >= BrowserOrder.Rating) Search();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception e) when (PersonalLibrary.IsError(e))
        {
            if (status != null) status.Text = e.Message;
            else Say(e.Message);
        }
        finally { if (_reconnecting == cts) _reconnecting = null; }
    }

    private async void ShowPersonalLibrary()
    {
        var dialog = PanelWindow("Personal library", 544);
        var export = new Button { Content = "Export…" };
        var import = new Button { Content = "Merge…" };
        var relink = new Button { Content = "Reconnect files" };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 48, Text = _settings.LibraryMessage };
        var info = new TextBlock { FontWeight = FontWeight.Bold };
        void Count()
        {
            var index = _settings.Catalogue.Snapshot();
            info.Text = $"{index.Records.Sum(r => r.Value.Length)} song cards · {_settings.Collections.Count} lists";
        }
        Count();
        var format = new FilePickerFileType("SidMixMe personal library") { Patterns = ["*.json"] };
        void Busy(bool busy) => relink.IsEnabled = import.IsEnabled = export.IsEnabled = !busy;
        export.Click += async (_, _) =>
        {
            Busy(true);
            try
            {
                var file = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    SuggestedFileName = "SidMixMe-library.json", DefaultExtension = "json", FileTypeChoices = [format],
                    ShowOverwritePrompt = true
                });
                if (file?.TryGetLocalPath() is not { } path) return;
                if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFullPath(path).Equals(Path.Combine(AppFolders.Data, "settings.json"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Choose a separate .json file for your library.");
                var data = _settings.Catalogue.Export(_settings.Collections);
                await Task.Run(() =>
                {
                    string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write)) JsonSerializer.Serialize(stream, data);
                        File.Move(temp, path, true);
                    }
                    finally { File.Delete(temp); }
                });
                message.Text = $"Exported {data.Records.Count} SIDs · {_settings.Catalogue.Unresolved} old paths without a fingerprint skipped.";
            }
            catch (Exception e) when (PersonalLibrary.IsError(e)) { message.Text = e.Message; }
            finally { Busy(false); }
        };
        import.Click += async (_, _) =>
        {
            Busy(true);
            try
            {
                var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { FileTypeFilter = [format], AllowMultiple = false, Title = "Merge personal library" });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                var data = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(path);
                    return PersonalLibrary.ReadPortable(stream);
                });
                if (!dialog.IsVisible || _closing) return;
                _settings.Catalogue.Merge(data, _settings.Collections);
                _settings.SaveLibrary();
                Count();
                ReconnectIfNeeded(true, message);
            }
            catch (Exception e) when (PersonalLibrary.IsError(e)) { message.Text = e.Message; }
            finally { Busy(false); }
        };
        relink.Click += (_, _) => ReconnectIfNeeded(true, message);
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12,
            Children =
            {
                info,
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "Export ratings, tags, notes, usage, crates and smart playlists as JSON. Music and file locations stay on this computer." },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "Merge combines tags, memberships and notes. Higher ratings and use counts win. Existing lists keep their rules. Reconnect finds matching SIDs in your configured folders." },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "A daily SQLite backup is created after changes and restored automatically if the library is damaged." },
                message, DialogButtons(dialog, "Close", relink, export, import)
            }
        } };
        await dialog.ShowDialog(this);
    }
}
