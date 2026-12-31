using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromMinutes(2) };
    private RecoveryStore? _recovery;
    private bool _autosaving;
    private TaskCompletionSource? _fileWork;

    private Window PanelWindow(string name, double width)
    {
        var dialog = new Window
        {
            Title = $"{name} - SidMixMe", Width = Math.Min(width, ClientSize.Width - 32),
            MaxHeight = ClientSize.Height - 32, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(); };
        return dialog;
    }

    private static StackPanel DialogButtons(Window dialog, string label, params Button[] actions)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        foreach (Button button in actions) buttons.Children.Add(button);
        var close = new Button { Content = label };
        close.Click += (_, _) => dialog.Close();
        buttons.Children.Add(close);
        return buttons;
    }

    private void WireProjects()
    {
        RecentButton.Click += (_, _) => ShowRecent();
        _document.ProjectReplacedOrSaved += ClearRecovery;
        _autosave.Tick += async (_, _) => await Autosave();
        _autosave.Start();
    }

    internal async Task Autosave()
    {
        if (_autosaving || _closing || _document.IsEditing) return;
        if (_document.UnsavedSnapshot is not { } snapshot)
        {
            ClearRecovery();
            return;
        }
        try
        {
            _autosaving = true;
            _recovery ??= RecoveryStore.Start(_document.FilePath);
            await _recovery.WriteAsync(snapshot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Autosave failed: {e.Message}");
        }
        finally { _autosaving = false; }
    }

    private void ClearRecovery()
    {
        var previous = _recovery;
        _recovery = null;
        try { previous?.Discard(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not remove autosaves: {e.Message}");
        }
    }

    internal async Task<bool> OfferRecovery()
    {
        try
        {
            foreach (RecoveryStore session in RecoveryStore.Interrupted())
            {
                try
                {
                    if (await ChooseBackup(session, interrupted: true)) return true;
                }
                finally
                {
                    if (_recovery != session) session.Dispose();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say($"Could not check autosaves: {e.Message}");
        }
        return false;
    }

    private async Task<bool> ChooseBackup(RecoveryStore session, bool interrupted)
    {
        string[] paths = session.Files;
        if (paths.Length == 0) return false;
        var dialog = PanelWindow("Recover a mix", 490);
        var heading = new TextBlock { Text = session.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var times = new ListBox { ItemsSource = paths.Select(p => File.GetLastWriteTime(p).ToString("G")).ToArray(), SelectedIndex = 0, MaxHeight = 180 };
        var open = new Button { Content = "Recover copy", Classes = { "accent" } };
        open.Click += (_, _) => { if (times.SelectedIndex >= 0) dialog.Close(paths[times.SelectedIndex]); };
        var discard = new Button { Content = "Discard backups", IsVisible = interrupted };
        discard.Click += (_, _) => dialog.Close("");
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 12, Children =
            {
                heading, new TextBlock { TextWrapping = TextWrapping.Wrap, Text = interrupted
                    ? "SidMixMe closed with unsaved changes. Choose an autosave to recover as a new mix. Your original stays untouched."
                    : "Choose an autosave to open as a new mix." },
                times, DialogButtons(dialog, "Later", discard, open)
            }
        };
        var choice = await dialog.ShowDialog<string?>(this);
        if (choice is null) return false;
        if (choice.Length == 0) { session.Discard(); return false; }
        try
        {
            Mix copy = MixFile.Load(choice, _settings.HvscFolder);
            if (!await MayDiscard()) return false;
            // Keep the other versions when going back to an earlier autosave of this session.
            bool keep = interrupted || _recovery == session;
            if (_recovery == session) _recovery = null;
            _document.OpenLoaded(copy, choice, recovered: true);
            if (keep) _recovery = session;
            ShowProject();
            await Autosave();
            await RepairProject(automatic: true);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Say($"Recovery failed: {e.Message}");
            return false;
        }
    }

    private void ShowRecent()
    {
        var menu = new ContextMenu { MaxWidth = Math.Min(600, ClientSize.Width - 40), MaxHeight = ClientSize.Height - 80 };
        foreach (string path in _settings.Recent)
        {
            var item = new MenuItem { Header = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 350 } };
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) =>
            {
                if (File.Exists(path)) await OpenProject(path);
                else
                {
                    _settings.Recent.Remove(path);
                    Say($"Removed missing project from Recent: {path}");
                }
            };
            menu.Items.Add(item);
        }
        if (_settings.Recent.Count == 0) menu.Items.Add(new MenuItem { Header = "No recent projects", IsEnabled = false });
        else
        {
            var clear = new MenuItem { Header = "Clear recent list" };
            clear.Click += (_, _) => _settings.Recent.Clear();
            menu.Items.Add(new Separator());
            menu.Items.Add(clear);
        }
        var versions = new MenuItem { Header = "Mix variants…" };
        versions.Click += (_, _) => ShowVariants();
        menu.Items.Add(versions);
        var repair = new MenuItem { Header = "Repair project…", IsEnabled = _document.Mix.ProjectTunes.Any() };
        repair.Click += async (_, _) => await RepairProject();
        menu.Items.Add(repair);
        var backups = new MenuItem { Header = "Recover an autosave…" };
        backups.Click += async (_, _) =>
        {
            if (_recovery is { } current)
            {
                try { await ChooseBackup(current, interrupted: false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message); }
            }
            else if (!await OfferRecovery()) Say("No autosave opened. Changed projects are backed up every two minutes.");
        };
        menu.Items.Add(backups);
        menu.Open(RecentButton);
        Menu = menu;
    }

    internal async Task OpenProject(string path)
    {
        if (_export is not null) { Say("Finish or cancel the current operation before opening a project."); return; }
        if (!await MayDiscard()) return;
        long revision = _document.Revision;
        string? hvsc = _settings.HvscFolder;
        bool package = ProjectPackage.IsPackage(path);
        Mix? opened = null;
        await FileWork(package ? "Import" : "Open", async (report, cancel) =>
        {
            string file = package ? await ProjectPackage.ImportAsync(path, report, cancel) : path;
            Mix mix = await Task.Run(() => MixFile.Load(file, hvsc), cancel);
            cancel.ThrowIfCancellationRequested();
            if (_document.Revision != revision || _document.IsEditing)
                throw new InvalidOperationException("The project changed. Your edits have been kept." + (package ? $" Open the imported copy at {file}" : ""));
            Say($"Opened: {file}");
            _document.OpenLoaded(mix, file, package);
            opened = mix;
            ShowProject();
            return null;
        });
        if (opened == _document.Mix) await RepairProject(automatic: true);
    }

    internal async Task ExportProject(string path, AudioExportOptions? options = null)
    {
        bool package = ProjectPackage.IsPackage(path);
        string snapshot = _document.Snapshot;
        string? hvsc = _settings.HvscFolder;
        await FileWork("Export", async (report, cancel) =>
        {
            Mix copy = await Task.Run(() => Mix.FromJson(snapshot), cancel);
            if (package) await ProjectPackage.ExportAsync(path, copy, hvsc, report, cancel);
            else await MixExport.ToFile(copy, _document.Stems, path, options ?? new AudioExportOptions(), report, cancel);
            return package ? $"Packed with its tunes: {path}" : $"Exported: {path}";
        });
    }

    private async Task FileWork(string operation, Func<Action<string, double>, CancellationToken, Task<string?>> work)
    {
        if (_export is not null) { Say("Something else is still running."); return; }
        _fileWork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var source = _export = new CancellationTokenSource();
        ShowSetlistButtons();
        WorkBar.Value = 0;
        WorkBar.IsVisible = CancelButton.IsVisible = true;
        Say($"{operation}…");
        void Report(string what, double done) => Dispatcher.UIThread.Post(() =>
        {
            if (_export != source) return;
            Say($"{what}  ·  {done:P0}");
            WorkBar.Value = done;
        });
        try
        {
            string? message = await work(Report, source.Token);
            if (message is not null) Say(message);
        }
        catch (OperationCanceledException) { Say($"{operation} cancelled."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException or NotSupportedException or ArgumentException)
        {
            Say($"{operation} failed: {e.Message}");
        }
        finally
        {
            _export = null;
            ShowSetlistButtons();
            WorkBar.IsVisible = CancelButton.IsVisible = false;
            _fileWork.SetResult();
            _fileWork = null;
        }
    }
}
