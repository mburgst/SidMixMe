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
    // One return from Check mix → Export. A later export always gets a fresh check.
    private (AudioExportOptions Options, string Snapshot)? _approvedExport;

    internal async Task<bool> ReviewExport(string path, AudioExportOptions options, Window? setup = null)
    {
        string snapshot = _document.Snapshot;
        bool full = setup is not null;
        if (!full && _approvedExport is { } approved)
        {
            _approvedExport = null;
            if (ReferenceEquals(approved.Options, options) && approved.Snapshot == snapshot) return true;
        }

        var dialog = PanelWindow("Check mix", 660);
        var progress = new ProgressBar { Maximum = 1, Height = 6 };
        var summary = new TextBlock { Text = "Checking project and destination…", TextWrapping = TextWrapping.Wrap, Name = "MasterSummary" };
        var issues = new ListBox { Height = Math.Clamp(ClientSize.Height - 365, 100, 152), Name = "ReviewLevels" };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var hear = new Button { Content = "Hear selection", IsEnabled = false };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var mono = new CheckBox { Content = "Mono", Name = "ReviewMono", IsEnabled = false };
        var jump = new Button { Content = "Go to", Name = "ReviewGoTo", IsEnabled = false };
        var levels = new Button { Content = "Check levels", IsEnabled = false, IsVisible = !full };
        var diagnose = new Button { Content = "Diagnose…", Name = "ReviewDiagnosis", IsEnabled = false };
        ToolTip.SetTip(diagnose, "Compare this passage without a layer or voice, then audition a level correction.");
        var accept = new CheckBox { Content = "Accept the listed warnings for this export", Name = "AcceptWarnings", IsVisible = false };
        var export = new Button { Content = "Queue export", Classes = { "accent" }, IsEnabled = false, Name = "QueueReviewed" };
        var guide = new Button { Content = "Guided audio check…", Name = "ReviewGuide", IsVisible = false };
        ToolTip.SetTip(guide, "Leave export setup and review the full mix. Saved decisions never bypass export checks.");
        var buttons = DialogButtons(dialog, "Cancel", guide, export);
        var duration = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Brush.Parse(Colours.Soft) };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8, Children =
            {
                summary, progress, duration, issues,
                new ScrollViewer { Content = detail, Height = 50 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { jump, hear, stop, mono, levels, diagnose } },
                accept, buttons
            }
        };
        bool busy = true;
        var list = new List<ExportFinding>();
        var audioIssues = new Dictionary<ExportFinding, MasterIssue>(ReferenceEqualityComparer.Instance);
        Mix? mix = null;
        MixPlan? plan = null;
        MixInspection? scan = null;
        using var loop = new InspectionLoop(_document, stop, mono, text => detail.Text = text);
        ExportFinding? go = null;
        using var source = new CancellationTokenSource();
        var token = source.Token;

        ExportFinding? Current() => list.ElementAtOrDefault(issues.SelectedIndex);
        void Refresh()
        {
            var current = Current();
            bool blocked = list.Any(i => i.Blocks);
            bool timed = current is { At: not null, Area: ReviewArea.Audio or ReviewArea.Tempo or ReviewArea.Transition };
            detail.Text = current?.Message ?? (busy ? "" : "Ready to export.");
            detail.Foreground = Brush.Parse(current?.Blocks == true ? Colours.Bad : Colours.Text);
            jump.Content = current?.Area switch
            {
                ReviewArea.Source => "Repair project…",
                ReviewArea.Marker => "Markers…",
                ReviewArea.Duration => "Target time…",
                ReviewArea.Setlist => "Setlist",
                ReviewArea.Output => setup is null ? "Choose file…" : "Options…",
                _ => "Go to"
            };
            jump.IsEnabled = !busy && current is not null;
            levels.IsEnabled = !busy && !blocked && plan is null;
            mono.IsEnabled = hear.IsEnabled = !busy && timed && plan is not null;
            diagnose.IsEnabled = !busy && current != null && audioIssues.ContainsKey(current);
            guide.IsVisible = !busy && scan != null && audioIssues.Count > 0;
            accept.IsVisible = list.Count > 0 && !blocked && !busy;
            export.IsEnabled = !busy && !blocked && (list.Count == 0 || accept.IsChecked == true);
        }
        void Populate()
        {
            issues.ItemsSource = list.Select(i =>
            {
                string prefix = i.At is double at ? TimelineView.Clock(at, true) + "   " : "";
                string label = $"{(i.Blocks ? "Fix" : "Check")} · {i.Area}   {prefix}{i.Message}";
                var row = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Brush.Parse(i.Blocks ? Colours.Bad : Colours.Text) };
                ToolTip.SetTip(row, label);
                return row;
            }).ToArray();
            if (list.Count > 0) issues.SelectedIndex = 0;
            Refresh();
        }
        void Hear()
        {
            if (!hear.IsEnabled || scan is null || plan is null || Current()?.At is not double at) return;
            double from = Math.Max(options.Range?.From ?? 0, at - 2);
            double to = Math.Min(Math.Min(options.Range?.To ?? plan.Length, plan.Length), at + 3);
            if (_document.Monitor == _document.Player) Seek(at);
            loop.Hear(scan, from, to);
        }
        async Task Scan(bool initial)
        {
            busy = true;
            accept.IsChecked = false;
            Refresh();
            try
            {
                if (initial)
                {
                    var pending = AudioQueue.Jobs.Where(j => j.Status.Pending || j.Status.State == ExportState.Interrupted)
                        .SelectMany(j => ExportReview.Paths(j.Path, j.Options)).ToArray();
                    var copy = await Task.Run(() => Mix.FromJson(snapshot), token);
                    mix = copy;
                    var checks = await Task.Run(() => ExportReview.Inspect(copy, path, options, pending, token), token);
                    token.ThrowIfCancellationRequested();
                    // The preceding setlist choice already confirmed this warning on the quick path.
                    list.AddRange(checks.Where(f => full || f.Area != ReviewArea.Setlist));
                    if (!full && list.Count == 0 && snapshot == _document.Snapshot)
                    {
                        dialog.Close(true);
                        return;
                    }
                    int blockers = list.Count(f => f.Blocks);
                    summary.Text = blockers > 0 ? $"Fix {blockers} issue(s) before exporting." :
                        $"Project check  ·  {list.Count} to review  ·  Audio levels not measured yet";
                    var primary = Path.GetExtension(path);
                    duration.Text = $"{Path.GetFileName(path)}   ·   {string.Join(" + ", options.Extensions(primary).Select(e => e[1..].ToUpperInvariant()))}   ·   ≈{options.TotalMiB(copy, primary):N1} MiB";
                    duration.MaxLines = 2;
                    duration.TextTrimming = TextTrimming.CharacterEllipsis;
                    Populate();
                    if (!full || blockers > 0) return;
                }
                summary.Text = "Preparing exact audio…";
                var reporter = new Progress<(string Stage, double Share)>(p =>
                {
                    if (!busy || !dialog.IsVisible) return;
                    summary.Text = $"{p.Stage}  ·  {p.Share:P0}";
                    progress.Value = p.Share;
                });
                var result = await MixExport.Inspect(mix!, _document.Stems, (stage, share) =>
                    ((IProgress<(string, double)>)reporter).Report((stage, share)), token, options.Range);
                token.ThrowIfCancellationRequested();
                scan = result;
                plan = result.Plan;
                var report = result.Report;
                if (!_document.IsEditing && snapshot == _document.Snapshot)
                    Navigator.SetReport(report, options.Range, _document.Revision);
                list.AddRange(report.Issues.Select(i =>
                {
                    string context = result.Context(i.At);
                    var decision = AudioReview.For(result, i).Status(mix!);
                    string prefix = decision == ReviewDecision.Pending ? "" : $"{decision} · ";
                    var finding = new ExportFinding(ReviewArea.Audio,
                        prefix + (context.Length > 0 ? $"{i.Description} · {context}" : i.Description), At: i.At);
                    audioIssues[finding] = i;
                    return finding;
                }));
                string loudness = report.Lufs is double level ? $"{level:F1} LUFS" : "Silence";
                string peak = double.IsFinite(report.TruePeakDb) ? $"{report.TruePeakDb:F1} dBTP" : "−∞ dBTP";
                summary.Text = $"{loudness}  ·  {peak}  ·  Limiter max {report.ReductionDb:F1} dB  ·  {list.Count} to review";
                progress.Value = 1;
                Populate();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                summary.Text = "Check failed. Correct this issue and try again.";
                list.Insert(0, new(ReviewArea.Output, ex.GetBaseException().Message, true));
                Populate();
            }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested && dialog.IsVisible) Refresh();
            }
        }
        issues.SelectionChanged += (_, _) => Refresh();
        accept.IsCheckedChanged += (_, _) => Refresh();
        hear.Click += (_, _) => Hear();
        IssueTrial? change = null;
        diagnose.Click += async (_, _) =>
        {
            if (scan == null || mix == null || Current() is not { } current ||
                !audioIssues.TryGetValue(current, out var issue)) return;
            loop.Dispose();
            change = await DiagnoseAudio(dialog, scan, mix, issue);
            if (change != null && dialog.IsVisible) dialog.Close(false);
        };

        bool guided = false;
        guide.Click += (_, _) => { guided = true; dialog.Close(false); };

        void Go()
        {
            if (!jump.IsEnabled) return;
            go = Current();
            dialog.Close(false);
        }
        jump.Click += (_, _) => Go();
        issues.DoubleTapped += (_, _) => { if (hear.IsEnabled) Hear(); else Go(); };
        levels.Click += async (_, _) => await Scan(false);
        export.Click += (_, _) => { if (export.IsEnabled) dialog.Close(true); };
        dialog.Closed += (_, _) => { source.Cancel(); loop.Dispose(); };
        var shown = dialog.ShowDialog<bool>(setup ?? this);
        await Scan(true);
        bool result = await shown;
        if (guided && !_closing)
        {
            setup?.Close();
            GuidedAudioCheck();
            return false;
        }
        if (change != null && !_closing)
        {
            setup?.Close();
            if (_document.IsEditing || _document.Snapshot != snapshot || !change.CanApply(_document.Mix))
                Say("Mix changed. Check the passage again.");
            else
            {
                _document.Edit(() => change.Apply(_document.Mix), "Adjust level after mix check");
                Say($"Changed {change.Target.Label}{(change.Local ? " in this passage" : "")} by {change.AdjustmentDb} dB. Undo with Ctrl+Z. Check again before export.");
            }
            return false;
        }
        if (go is not null && !_closing)
        {
            if (setup is not null && go.Area == ReviewArea.Output) return false;
            setup?.Close();
            await FindExportIssue(go);
        }
        if (!result) return false;
        if (snapshot != _document.Snapshot)
        {
            Say("The mix changed during the check. Export again to check the current mix.");
            return false;
        }
        if (full) _approvedExport = (options, snapshot);
        return true;
    }

    private async Task FindExportIssue(ExportFinding finding)
    {
        switch (finding.Area)
        {
            case ReviewArea.Source: await RepairProject(); return;
            case ReviewArea.Duration: ChooseTarget(); return;
            case ReviewArea.Setlist: SetlistBox.Focus(); return;
            case ReviewArea.Marker: EditMarkers(finding.At ?? 0); return;
            case ReviewArea.Output: await Export(); return;
        }
        if (finding.ClipId is string id && _document.Mix.Clips.Find(c => c.Id == id) is { } clip)
        {
            _document.Select(clip);
            Timeline.Reveal(clip);
        }
        if (finding.At is double at) Seek(Math.Min(at, _document.Player.Plan.Length));
        Timeline.Focus();
    }
}
