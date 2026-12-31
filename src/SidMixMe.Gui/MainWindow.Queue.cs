using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private AudioExportQueue? _audioQueue;
    private AudioExportQueue AudioQueue => _audioQueue ??= new(_document.Stems, Path.Combine(AppFolders.Data, "audio-exports.json"));
    private Window? _queueWindow;
    private bool _keepExports;

    private void OfferExports()
    {
        if (_closing) return;
        if (AudioQueue.Warning is { } warning) Say(warning);
        else if (AudioQueue.Jobs.Any(j => j.Status.State == ExportState.Interrupted)) ShowQueue();
    }

    private async void NotifyExport(AudioExportJob job)
    {
        ExportButton.Content = "Queue…";
        Say($"Queued {Path.GetFileName(job.Path)}. Open the export queue with Ctrl+Shift+E.");
        await job.Completion;
        if (_closing) return;
        if (!AudioQueue.Active) ExportButton.Content = "Export…";
        if (_export is not null) return;
        var status = job.Status;
        Say(status.State switch
        {
            ExportState.Failed => $"Export failed. {status.Error}  ·  Retry with Ctrl+Shift+E.",
            ExportState.Cancelled => $"Export cancelled. {job.Path}",
            _ => $"Exported {job.Path}  ·  {status.Active.TotalSeconds:N1} s"
        });
    }

    private async Task<bool> AllowCancelQueue()
    {
        var dialog = PanelWindow("Exports in progress", 520);
        var stop = new Button { Content = "Cancel exports and quit" };
        var keep = new Button { Content = "Save queue and quit", IsEnabled = AudioQueue.CanRestore };
        stop.Click += (_, _) => { _keepExports = false; dialog.Close(true); };
        keep.Click += (_, _) => { _keepExports = true; dialog.Close(true); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 16, Children =
            {
                new TextBlock { Text = AudioQueue.Warning ??
                    "Save to resume from verified audio. FLAC and MP3 rebuild their encoder state from saved PCM. Cancel removes partial audio.", TextWrapping = TextWrapping.Wrap },
                DialogButtons(dialog, "Keep open", keep, stop)
            }
        };
        return await dialog.ShowDialog<bool>(this);
    }

    private async void ShowQueue()
    {
        if (_queueWindow is not null) { _queueWindow.Activate(); return; }
        var dialog = _queueWindow = PanelWindow("Export queue", 610);
        var jobs = AudioQueue.Jobs;
        var list = new ListBox { Name = "QueuedExports", Height = Math.Min(142, ClientSize.Height - 410) };
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var timings = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var bar = new ProgressBar { Maximum = 1, Height = 6 };
        var up = new Button { Content = "Up", Name = "QueueUp" };
        var down = new Button { Content = "Down", Name = "QueueDown" };
        var first = new Button { Content = "Run next", Name = "QueueFirst" };
        var remaining = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var pause = new Button { Content = "Pause" };
        var stop = new Button { Content = "Cancel job" };
        var clear = new Button { Content = "Clear finished" };
        var restore = new Button { Content = "Restore all" };
        var another = new Button { Content = "Add export…" };
        var saveAs = new Button { Content = "Retry as…", Name = "RetryAs" };
        var explanation = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var states = new List<TextBlock>();
        AudioExportJob? audit = null;
        bool checking = false;
        string? verdict = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        AudioExportJob? Current() => list.SelectedIndex >= 0 && list.SelectedIndex < jobs.Count ? jobs[list.SelectedIndex] : null;
        static string Time(TimeSpan value) => TimelineView.Clock(value.TotalSeconds, false);
        void Refresh()
        {
            for (int i = 0; i < states.Count; i++)
            {
                var job = jobs[i];
                states[i].Text = $"{job.Status.State}   ·   {string.Join(" + ", job.Options.Extensions(Path.GetExtension(job.Path)).Select(e => e[1..].ToUpperInvariant()))}   ·   {Path.GetFileName(job.Path)}   ·   {job.Queued.ToLocalTime():g}";
            }
            var status = Current()?.Status;
            var selected = Current();
            first.IsEnabled = up.IsEnabled = selected != null && AudioQueue.CanMove(selected, -1);
            down.IsEnabled = selected != null && AudioQueue.CanMove(selected, 1);
            remaining.Text = AudioQueue.Active ? $"Queue ≈{Time(AudioQueue.RemainingWork())} of work" : "";
            restore.IsVisible = jobs.Any(j => j.Status.State == ExportState.Interrupted);
            saveAs.IsVisible = status?.State is ExportState.Interrupted or ExportState.Failed or ExportState.Cancelled;
            explanation.Text = AudioQueue.Warning ?? (restore.IsVisible
                ? "Restore reuses verified audio checkpoints. Completed formats are checked before reuse. Discard removes recovery data."
                : "Closing keeps the queue running. Save queue and quit keeps audio checkpoints. Cancel removes partial audio.");
            clear.IsEnabled = jobs.Any(j => !j.Status.Pending && j.Status.State != ExportState.Interrupted);
            another.IsEnabled = _document.Mix.ProjectTunes.Any() && _export is null;
            pause.IsEnabled = status is not null && (status.State != ExportState.Complete || !checking && Current()!.CanVerify);
            pause.Content = status?.State switch
            {
                ExportState.Paused => "Resume",
                ExportState.Interrupted => "Restore",
                ExportState.Complete => "Verify",
                ExportState.Failed or ExportState.Cancelled => "Retry",
                _ => "Pause"
            };
            stop.IsEnabled = status?.Pending == true || status?.State == ExportState.Interrupted;
            stop.Content = status?.State == ExportState.Interrupted ? "Discard job" : "Cancel job";
            bar.Value = status?.Fraction ?? 0;
            if (status is null)
            {
                line.Text = "No exports in the queue.";
                timings.Text = detail.Text = "";
                return;
            }
            string eta = status.Remaining is { } rest && status.State == ExportState.Running ? $"   ·   ≈{Time(rest)} left" : "";
            string stage = status.State is ExportState.Running or ExportState.Complete ? status.Stage : status.State.ToString();
            var current = Current()!;
            string size = current.Bytes > 0 ? $"   ·   {current.Bytes / 1048576d:N2} MiB" : "";
            line.Text = $"{stage}   ·   {status.Fraction:P0}   ·   {status.Active.TotalSeconds:N1} s active{eta}{size}";
            timings.Text = status.Timings;
            if (audit == current)
            {
                detail.Foreground = Brush.Parse(verdict is null ? Colours.Soft : Colours.Bad);
                detail.Text = checking ? "Checking SHA-256…" : verdict ?? $"All SHA-256 checksums match. {current.Path}";
                return;
            }
            detail.Foreground = Brush.Parse(status.Error is null ? Colours.Soft : Colours.Bad);
            string reused = current.ReusedFrames > 0 ? $"Recovered {current.ReusedFrames / (double)Player.SampleRate:N1} s of audio. " : "";
            if (current.RecoveryLimited && status.Pending) reused += "Checkpoint storage limited. Some audio may restart. ";
            detail.Text = status.Error ?? reused + (status.Report is { Lufs: double level } report && Current()!.Options.TargetLufs is double target
                ? $"Master ≈{level + report.GainDb(target):F1} LUFS  ·  True peak {report.TruePeakDb + report.GainDb(target):F1} dBTP before encoding"
                : status.State == ExportState.Paused ? "Encoding paused. Shared voice rendering for playback may continue." : current.Path);
        }
        void Reload()
        {
            list.ItemsSource = null;
            states.Clear();
            foreach (var job in jobs)
            {
                var row = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(row, job.Path);
                states.Add(row);
            }
            list.ItemsSource = states.ToArray();
            list.SelectedIndex = jobs.Count - 1;
            if (jobs.Count > 0) list.ScrollIntoView(jobs.Count - 1);
            Refresh();
        }

        void Move(int direction)
        {
            if (Current() is not { } job) return;
            try
            {
                if (!AudioQueue.MoveWaiting(job, direction)) return;
                Reload();
                list.SelectedIndex = jobs.ToList().IndexOf(job);
                list.ScrollIntoView(list.SelectedIndex);
            }
            catch (IOException ex) { audit = job; verdict = ex.Message; Refresh(); }
        }
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        first.Click += (_, _) => Move(int.MinValue);

        pause.Click += async (_, _) =>
        {
            if (Current() is not { } job) return;
            switch (job.Status.State)
            {
                case ExportState.Complete:
                    audit = job;
                    checking = true;
                    verdict = null;
                    Refresh();
                    verdict = await Task.Run(job.VerifyOutputHashes);
                    checking = false;
                    if (!dialog.IsVisible) return;
                    break;
                case ExportState.Paused: job.Resume(); break;
                case ExportState.Interrupted:
                case ExportState.Failed:
                case ExportState.Cancelled:
                    try { NotifyExport(AudioQueue.Retry(job)); Reload(); }
                    catch (IOException ex) { audit = job; verdict = ex.Message; Refresh(); }
                    return;
                default: job.Pause(); break;
            }
            Refresh();
        };
        restore.Click += (_, _) =>
        {
            try
            {
                foreach (var job in AudioQueue.RestoreInterrupted()) NotifyExport(job);
                Reload();
            }
            catch (IOException ex) { audit = Current(); verdict = ex.Message; Refresh(); }
        };
        stop.Click += (_, _) =>
        {
            if (Current() is { } job && job.Status.State == ExportState.Interrupted) { AudioQueue.Forget(job); Reload(); }
            else { Current()?.Cancel(); Refresh(); }
        };
        clear.Click += (_, _) => { AudioQueue.ClearFinished(); Reload(); };
        saveAs.Click += async (_, _) =>
        {
            if (Current() is not { } job) return;
            string ending = Path.GetExtension(job.Path).ToLowerInvariant();
            try
            {
                var picked = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Retry with an unused filename", DefaultExtension = ending[1..],
                    SuggestedFileName = Path.GetFileNameWithoutExtension(job.Path) + " (2)" + ending,
                    FileTypeChoices = [ExportFiles.First(e => e.Ending == ending).Type]
                });
                if (!dialog.IsVisible || picked?.TryGetLocalPath() is not string path) return;
                if (!Path.HasExtension(path)) path += ending;
                NotifyExport(AudioQueue.Retry(job, path));
                audit = null;
                Reload();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or NotSupportedException)
            {
                audit = job;
                verdict = ex.Message;
                Refresh();
            }
        };
        another.Click += (_, _) => dialog.Close(true);
        timer.Tick += (_, _) => Refresh();
        list.SelectionChanged += (_, _) => { if (states.Count == jobs.Count) Refresh(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 7, Children =
            {
                explanation,
                list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { first, up, down, remaining } },
                bar, line, timings, new ScrollViewer { MaxHeight = 58, Content = detail },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pause, stop, restore, clear } },
                DialogButtons(dialog, "Close", saveAs, another)
            }
        };
        Reload();
        timer.Start();
        bool add = await dialog.ShowDialog<bool>(this);
        timer.Stop();
        _queueWindow = null;
        if (add) await Export();
    }
}
