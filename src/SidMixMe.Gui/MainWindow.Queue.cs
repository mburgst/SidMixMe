using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
                    "Save open jobs for the next start or cancel them. Interrupted files will be encoded from the beginning.", TextWrapping = TextWrapping.Wrap },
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
        var pause = new Button { Content = "Pause" };
        var stop = new Button { Content = "Cancel job" };
        var clear = new Button { Content = "Clear finished" };
        var restore = new Button { Content = "Restore all" };
        var another = new Button { Content = "Add export…" };
        var explanation = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var states = new List<TextBlock>();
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
            restore.IsVisible = jobs.Any(j => j.Status.State == ExportState.Interrupted);
            explanation.Text = AudioQueue.Warning ?? (restore.IsVisible
                ? "Restore saved jobs to restart unfinished files. Already completed formats are kept. Close to decide later."
                : "Each export uses the mix as it was when queued. Closing this window keeps the queue running.");
            clear.IsEnabled = jobs.Any(j => !j.Status.Pending && j.Status.State != ExportState.Interrupted);
            another.IsEnabled = _document.Mix.Tunes.Any() && _export is null;
            pause.IsEnabled = status is not null && status.State != ExportState.Complete;
            pause.Content = status?.State switch
            {
                ExportState.Paused => "Resume",
                ExportState.Interrupted => "Restore",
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
            detail.Foreground = Brush.Parse(status.Error is null ? Colours.Soft : Colours.Bad);
            detail.Text = status.Error ?? (status.Report is { Lufs: double level } report && Current()!.Options.TargetLufs is double target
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

        pause.Click += (_, _) =>
        {
            if (Current() is not { } job) return;
            switch (job.Status.State)
            {
                case ExportState.Paused: job.Resume(); break;
                case ExportState.Interrupted:
                case ExportState.Failed:
                case ExportState.Cancelled:
                    NotifyExport(AudioQueue.Retry(job));
                    Reload();
                    return;
                default: job.Pause(); break;
            }
            Refresh();
        };
        restore.Click += (_, _) =>
        {
            foreach (var job in jobs.Where(j => j.Status.State == ExportState.Interrupted).ToArray())
                NotifyExport(AudioQueue.Retry(job));
            Reload();
        };
        stop.Click += (_, _) =>
        {
            if (Current() is { } job && job.Status.State == ExportState.Interrupted) { AudioQueue.Forget(job); Reload(); }
            else { Current()?.Cancel(); Refresh(); }
        };
        clear.Click += (_, _) => { AudioQueue.ClearFinished(); Reload(); };
        another.Click += (_, _) => dialog.Close(true);
        timer.Tick += (_, _) => Refresh();
        list.SelectionChanged += (_, _) => { if (states.Count == jobs.Count) Refresh(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                explanation,
                list, bar, line, timings, new ScrollViewer { MaxHeight = 58, Content = detail },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pause, stop, restore, clear } },
                DialogButtons(dialog, "Close", another)
            }
        };
        Reload();
        timer.Start();
        bool add = await dialog.ShowDialog<bool>(this);
        timer.Stop();
        _queueWindow = null;
        if (add) await Export();
    }

    private async Task CheckMaster(Window owner, MixRange? range = null)
    {
        var dialog = PanelWindow("Check mix", 560);
        var progress = new ProgressBar { Maximum = 1, Height = 6 };
        var summary = new TextBlock { Text = "Preparing exact audio…", TextWrapping = TextWrapping.Wrap, Name = "MasterSummary" };
        var issues = new ListBox { Height = 155, Name = "ReviewLevels" };
        var hear = new Button { Content = "Hear selection", IsEnabled = false };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var close = new Button { Content = "Cancel" };
        close.Click += (_, _) => dialog.Close();
        bool playing = false;
        MixPlan? plan = null;
        MasterReport? report = null;
        void Stop()
        {
            if (playing) _document.Player.Stop();
            playing = stop.IsEnabled = false;
        }
        void Hear()
        {
            if (issues.SelectedIndex < 0 || plan is null || report is null) return;
            double at = report.Issues[issues.SelectedIndex].At;
            double from = Math.Max(0, at - 2);
            Seek(at);
            _document.Player.PlayLoop(from, Math.Min(plan.Length, at + 3), plan);
            playing = stop.IsEnabled = true;
        }
        hear.Click += (_, _) => Hear();
        stop.Click += (_, _) => Stop();
        issues.DoubleTapped += (_, _) => Hear();
        issues.SelectionChanged += (_, _) => hear.IsEnabled = issues.SelectedIndex >= 0;
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                summary, progress, issues,
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Stereo before encoding and optional normalisation. Double-click a warning to hear that part of the mix." },
                new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal, Spacing = 8, Children = { hear, stop, close } }
            }
        };
        using var source = new CancellationTokenSource();
        dialog.Closed += (_, _) => { source.Cancel(); Stop(); };
        string snapshot = _document.Snapshot;
        var shown = dialog.ShowDialog(owner);
        try
        {
            var mix = await Task.Run(() => Mix.FromJson(snapshot), source.Token);
            var reporter = new Progress<(string Stage, double Share)>(p =>
            {
                if (report is not null || !dialog.IsVisible) return;
                summary.Text = $"{p.Stage}  ·  {p.Share:P0}";
                progress.Value = p.Share;
            });
            (report, plan) = await MixExport.Check(mix, _document.Stems, (stage, share) =>
                ((IProgress<(string, double)>)reporter).Report((stage, share)), source.Token, range);
            string loudness = report.Lufs is double level ? $"{level:F1} LUFS" : "Silence";
            string peak = double.IsFinite(report.TruePeakDb) ? $"{report.TruePeakDb:F1} dBTP" : "−∞ dBTP";
            summary.Text = $"{loudness}  ·  {peak}  ·  Limiter max {report.ReductionDb:F1} dB\n"
                + (report.Issues.Count > 0 ? $"{report.Issues.Count} places to review" : "No warnings.");
            progress.Value = 1;
            issues.ItemsSource = report.Issues.Select(i => $"{TimelineView.Clock(i.At, true)}   ·   {i.Message}").ToArray();
            if (report.Issues.Count > 0) issues.SelectedIndex = 0;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) { summary.Text = $"Cannot check mix. {ex.GetBaseException().Message}"; }
        close.Content = "Close";
        await shown;
    }
}
