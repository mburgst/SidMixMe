using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Library;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void RefreshScan()
    {
        var facts = _document.Facts;
        var scanner = facts.Scanner;
        facts.DeferBackground = _typing.IsEnabled || _finding != 0 || _document.Player.IsPlaying ||
            _document.Monitor.IsAuditioning || _document.Monitor.IsPlaying;
        if (scanner.Request is { } request)
        {
            scanner.Busy = facts.DeferBackground || facts.BrowserBusy
                || _export is not null || _document.Stems.Status.Running > 0;
            var status = scanner.Status;
            LibraryScanButton.Content = request.Paused ? "Scan paused…" : scanner.Busy ? "Scan waiting…"
                : status.Total == 0 ? "Scanning…" : $"Scanning {status.Done * 100 / status.Total}%…";
        }
        else
        {
            if (_settings.BackgroundScan is not null)
            {
                _settings.BackgroundScan = null;
                _settings.Save();
                _factsGrown = true;
            }
            LibraryScanButton.Content = "Analyse library…";
        }
    }

    private async void ShowLibraryScan()
    {
        FoldersButton.Flyout?.Hide();
        Window dialog = PanelWindow("Analyse library", 498);
        var scanner = _document.Facts.Scanner;
        ScanRequest? initial = scanner.Request;
        var folders = new List<string>();
        if (_settings.HvscFolder is { } root) folders.Add(root);
        folders.AddRange(_settings.Folders);
        if (initial is not null && !folders.Contains(initial.Folder)) folders.Add(initial.Folder);
        var choose = new ComboBox
        {
            Name = "ScanFolder", ItemsSource = folders, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = folders.Count == 0 ? -1 : initial is null ? 0 : folders.IndexOf(initial.Folder)
        };
        var songs = new CheckBox { Content = "Include all subtunes", IsChecked = initial?.AllSongs == true };
        int[] limits = [10, 25, 50, 100];
        var duty = new ComboBox
        {
            Name = "ScanDuty", ItemsSource = limits.Select(n => $"{n}% of one worker").ToArray(),
            SelectedIndex = Array.IndexOf(limits, initial?.Duty ?? 25), HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Name = "ScanStatus" };
        var file = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1 };
        var start = new Button { Content = "Start scan", Classes = { "accent" } };
        var pause = new Button { Content = "Pause" };
        var stop = new Button { Content = "Stop scan" };

        void Refresh()
        {
            var progress = scanner.Status;
            var request = scanner.Request;
            start.IsVisible = choose.IsEnabled = songs.IsEnabled = duty.IsEnabled = request is null;
            start.IsEnabled = scanner.Completion.IsCompleted && choose.SelectedIndex >= 0;
            pause.IsVisible = stop.IsVisible = request is not null;
            pause.Content = request?.Paused == true ? "Resume" : "Pause";
            string text = request is null ? progress.Message ?? "Ready to scan."
                : request.Paused ? "Paused." : scanner.Busy ? "Waiting for playback, renders or search."
                : progress.Total == 0 ? "Finding SID files…" : "Analysing tempo and key…";
            if (folders.Count == 0) text = "Add a folder or choose your HVSC under Folders first.";
            if (progress.Total > 0)
            {
                text += $"  {progress.Done:N0} / {progress.Total:N0} files";
                if (progress.Remaining > 0 && request is { Paused: false } && !scanner.Busy)
                {
                    var eta = TimeSpan.FromSeconds(progress.Remaining);
                    text += $"  ·  ~{(int)eta.TotalHours}:{eta.Minutes:D2}:{eta.Seconds:D2} left";
                }
                text += $"\nSongs: {progress.Analysed:N0} new  ·  {progress.Reused:N0} cached  ·  {progress.Errors:N0} errors";
            }
            status.Text = text;
            file.Text = progress.File;
            bar.IsIndeterminate = request is { Paused: false } && progress.Total == 0 && !scanner.Busy;
            bar.Value = (double)progress.Done / Math.Max(1, progress.Total);
        }

        void Remember()
        {
            _settings.BackgroundScan = scanner.Request;
            _settings.Save();
            Refresh();
        }

        start.Click += (_, _) =>
        {
            if (choose.SelectedItem is not string path || duty.SelectedIndex < 0 || !scanner.Completion.IsCompleted) return;
            pause.IsEnabled = stop.IsEnabled = true;
            scanner.Busy = _typing.IsEnabled || _finding != 0 || _document.Player.IsPlaying || _document.Monitor.IsAuditioning || _document.Monitor.IsPlaying || _document.Facts.BrowserBusy
                || _export is not null || _document.Stems.Status.Running > 0;
            scanner.Start(new ScanRequest(path, songs.IsChecked == true, limits[duty.SelectedIndex]));
            Remember();
        };
        pause.Click += (_, _) =>
        {
            scanner.Pause(scanner.Request?.Paused != true);
            Remember();
        };
        stop.Click += (_, _) =>
        {
            scanner.Cancel();
            _settings.BackgroundScan = null;
            _settings.Save();
            stop.IsEnabled = pause.IsEnabled = false;
        };

        var panel = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Folder including subfolders", FontWeight = FontWeight.SemiBold },
                choose, songs, duty,
                new TextBlock
                {
                    Text = "Scan for BPM and key in the background. Playback and rendering have priority. " +
                        "After a restart the scan rechecks file contents and skips completed analyses. Closing this window lets the scan continue.",
                    TextWrapping = TextWrapping.Wrap
                },
                bar, status, file, DialogButtons(dialog, "Close", start, pause, stop)
            }
        };
        dialog.Content = new ScrollViewer { Content = panel };
        Refresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        try { await dialog.ShowDialog(this); }
        finally { timer.Stop(); }
    }
}
