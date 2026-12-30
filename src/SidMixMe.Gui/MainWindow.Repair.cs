using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async Task RepairProject(bool automatic = false)
    {
        if (_closing || _document.IsEditing) return;
        var project = _document.Mix;
        long revision = _document.Revision;
        bool Current() => !_closing && _document.Mix == project && _document.Revision == revision && !_document.IsEditing;
        var snapshot = _document.Snapshot;
        List<SourceProblem> issues;
        try { issues = await Task.Run(() => ProjectRepair.Inspect(Mix.FromJson(snapshot))); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            Say($"Could not check the project files. {ex.Message}");
            return;
        }
        if (!Current()) return;
        if (issues.Count == 0)
        {
            if (!automatic) Say("All SID files are available. No recorded fingerprints differ.");
            return;
        }
        _document.Monitor.Stop();
        using var lifetime = new CancellationTokenSource();
        var cancel = lifetime.Token;
        var dialog = PanelWindow("Repair project", 650);
        var sources = new ComboBox
        {
            Name = "RepairSources", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = issues.Select((i, n) => $"{n + 1}.  {(i.Changed ? "Changed or unreadable" : "Missing")}  ·  {i.Name}  ·  Song {string.Join(", ", i.Songs)}").ToArray(),
            SelectedIndex = 0
        };
        var alternatives = new ComboBox { Name = "RepairCandidates", HorizontalAlignment = HorizontalAlignment.Stretch };
        var original = new TextBlock { TextTrimming = TextTrimming.PrefixCharacterEllipsis };
        var location = new TextBlock { TextTrimming = TextTrimming.PrefixCharacterEllipsis };
        var info = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var progress = new TextBlock { Name = "RepairStatus", TextTrimming = TextTrimming.CharacterEllipsis };
        var play = new Button { Content = "Listen" };
        var choose = new Button { Content = "Use file" };
        var clear = new Button { Content = "Clear" };
        var map = new Button { Content = "Map folder…" };
        var browse = new Button { Content = "Choose SID…" };
        var search = new Button { Content = "Search folder…" };
        var skip = new Button { Content = "Stop search", IsVisible = false };
        var apply = new Button { Content = "Apply", IsEnabled = false, Classes = { "accent" } };
        var controls = new StackPanel
        {
            Spacing = 8, Children =
            {
                sources, original, alternatives, location,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { play, choose, clear, browse } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { search, map } },
                info
            }
        };
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 9, Children =
                {
                    new TextBlock
                    {
                        Text = "Identical files are selected automatically. Listen and use a file to accept a different version. Apply updates the setlist and timeline in one undo step.",
                        TextWrapping = TextWrapping.Wrap
                    },
                    controls, progress, skip, DialogButtons(dialog, "Cancel", apply)
                }
            }
        };
        SourceProblem Source() => issues[Math.Max(0, sources.SelectedIndex)];
        RepairCandidate? Candidate() => Source().Choices.ElementAtOrDefault(alternatives.SelectedIndex);
        void Stop()
        {
            if (_document.Monitor.IsAuditioning) _document.Monitor.Stop();
            play.Content = "Listen";
        }
        void Describe()
        {
            var issue = Source();
            var pick = Candidate();
            location.Text = pick?.File ?? "No match. Choose a SID or search another folder.";
            ToolTip.SetTip(location, location.Text);
            choose.IsEnabled = play.IsEnabled = pick != null;
            clear.IsEnabled = issue.Selection != null;
            map.IsEnabled = issue.Folder.Length > 0;
            info.Text = issue.Selection is { } chosen
                ? $"{(issue.Exact(chosen) ? "Exact match" : "Accepted replacement")}   ·   {Path.GetFileName(chosen.File)}"
                : "Unresolved. Map folder… also checks subfolders at the new location.";
            ToolTip.SetTip(info, issue.Selection?.File ?? issue.Folder);
            int count = issues.Count(i => i.Selection != null);
            progress.Text = $"{count} of {issues.Count} files ready  ·  {issues.Count - count} unresolved";
            apply.IsEnabled = controls.IsEnabled && count > 0;
        }
        void Show(RepairCandidate? focus = null)
        {
            Stop();
            var issue = Source();
            original.Text = issue.File;
            ToolTip.SetTip(original, issue.File);
            alternatives.ItemsSource = issue.Choices.Select(c => string.Join("  ·  ", new[]
            {
                issue.Exact(c) ? "Exact" : issue.Expected == null ? "Unverified" : "Different",
                c.Header.Title, c.Header.Author, Path.GetFileName(c.File)
            }.Where(s => !string.IsNullOrWhiteSpace(s)))).ToArray();
            alternatives.SelectedIndex = issue.Choices.Count == 0 ? -1 : Math.Max(0, issue.Choices.FindIndex(c => c.File == (focus ?? issue.Selection)?.File));
            Describe();
        }
        async Task Commit()
        {
            var change = await Task.Run(() => ProjectRepair.Prepare(issues, project, _document.Stems), cancel);
            cancel.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidOperationException("The project changed. Open Repair project again.");
            _document.Player.Stop();
            _document.Edit(change);
            int n = issues.Count(i => i.Selection != null);
            dialog.Close();
            Say($"Repaired {n} of {issues.Count} SID files. Save the project to keep the new links. Ctrl+Z to undo.");
        }
        async Task Work(Func<Task> action)
        {
            Stop();
            controls.IsEnabled = apply.IsEnabled = false;
            progress.Text = "Checking SID files…";
            try { await action(); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                progress.Text = ex.Message;
                ToolTip.SetTip(progress, ex.Message);
            }
            finally
            {
                controls.IsEnabled = true;
                apply.IsEnabled = issues.Any(i => i.Selection != null);
            }
        }
        async Task<bool> SearchRoots(string[] roots)
        {
            using var scan = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            void Skip(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => scan.Cancel();
            skip.Click += Skip;
            skip.IsVisible = true;
            IProgress<int> report = new Progress<int>(n =>
            {
                if (!controls.IsEnabled && !cancel.IsCancellationRequested) progress.Text = $"Checking library…  {n:N0} files";
            });
            try { await Task.Run(() => ProjectRepair.Search(issues, roots, report.Report, scan.Token), scan.Token); }
            catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
            finally { skip.Click -= Skip; skip.IsVisible = false; }
            cancel.ThrowIfCancellationRequested();
            Show();
            return !scan.IsCancellationRequested;
        }
        dialog.Opened += async (_, _) => await Work(async () =>
        {
            var roots = new List<string>(_settings.Folders);
            if (_settings.HvscFolder is { } hvsc) roots.Add(hvsc);
            if (await SearchRoots([.. roots]) && automatic && issues.All(i => i.Selection != null)) await Commit();
        });
        dialog.Closed += (_, _) => { lifetime.Cancel(); Stop(); };
        sources.SelectionChanged += (_, _) => Show();
        alternatives.SelectionChanged += (_, _) => { Stop(); Describe(); };
        play.Click += (_, _) =>
        {
            if (_document.Monitor.IsAuditioning) Stop();
            else if (Candidate() is { } pick)
            {
                _document.Audition(pick.File, Source().Songs[0]);
                play.Content = "Stop";
            }
        };
        choose.Click += (_, _) => { Source().Selection = Candidate(); Describe(); };
        clear.Click += (_, _) => { Source().Selection = null; Describe(); };
        browse.Click += async (_, _) => await Work(async () =>
        {
            var files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Replacement SID", FileTypeFilter = [new FilePickerFileType("SID tune") { Patterns = ["*.sid", "*.SID"] }]
            });
            cancel.ThrowIfCancellationRequested();
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) { Describe(); return; }
            var item = await Task.Run(() => RepairCandidate.Read(path), cancel);
            cancel.ThrowIfCancellationRequested();
            if (!Source().Add(item)) throw new InvalidDataException("The replacement lacks a song used by this project.");
            Show(item);
        });
        async Task PickRoot(bool mapping)
        {
            var list = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = mapping ? $"New location of {Source().Folder}" : "Search for missing tunes"
            });
            cancel.ThrowIfCancellationRequested();
            if (list.FirstOrDefault()?.TryGetLocalPath() is not { } path) { Describe(); return; }
            if (!mapping) { await SearchRoots([path]); return; }
            var from = Source().Folder;
            int n = await Task.Run(() => ProjectRepair.MapFolder(issues, from, path, cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            Show();
            if (n == 0) progress.Text = "No matching relative paths with all required songs.";
        }
        map.Click += async (_, _) => await Work(() => PickRoot(true));
        search.Click += async (_, _) => await Work(() => PickRoot(false));
        apply.Click += async (_, _) => await Work(Commit);
        Show();
        await dialog.ShowDialog(this);
    }
}
