using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async Task<IssueTrial?> DiagnoseAudio(Window owner, MixInspection scan, Mix mix, MasterIssue issue)
    {
        var dialog = PanelWindow("Diagnose audio", 600);
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 60, MaxLines = 4,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var findings = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 48, MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var targets = scan.Targets(mix, issue);
        var choice = new ComboBox { Name = "IssueTarget", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = targets.Select(t => t.Label).ToArray(), SelectedIndex = targets.Length > 0 ? 0 : -1 };
        var test = new Button { Content = "Test selection", IsEnabled = targets.Length > 0, Name = "IssueTest" };
        var local = new CheckBox { Content = "This passage only", IsChecked = true, Name = "IssueLocal" };
        ToolTip.SetTip(local, "Apply a separate gain envelope with 100 ms ramps around this warning. Clear to adjust the entire source.");
        var back = new Button { Content = "Previous", Name = "IssuePrevious" };
        var next = new Button { Content = "Next", Name = "IssueNext" };
        var where = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var parts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false,
            Children = { back, where, next } };
        int part = 0;
        var a = new Button { Content = "Original", IsEnabled = false };
        var minus = new Button { Content = "Without", IsEnabled = false };
        var b = new Button { Content = "Suggestion", IsEnabled = false, Name = "IssueSuggestion" };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var mono = new CheckBox { Content = "Mono" };
        var apply = new Button { Content = "Apply level", IsEnabled = false, Name = "IssueApply", Classes = { "accent" } };
        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        using var loop = new InspectionLoop(_document, stop, mono, msg => hint.Text = msg);
        IssueTrial? trial = null;
        string time = TimelineView.Clock(issue.At, true);
        if (issue.Duration >= 0.001) time += " – " + TimelineView.Clock(issue.At + issue.Duration, true);
        var scope = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { Text = $"{time}   ·   {issue.Description}", TextWrapping = TextWrapping.Wrap,
                    FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Compare a tune, insert or SID voice in the processed mix." },
                choice, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { test, local } },
                findings, parts,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { a, minus, b, stop, mono } },
                hint,
                scope,
                DialogButtons(dialog, "Cancel", apply)
            }
        };
        void Part(int selected)
        {
            if (trial == null) return;
            loop.Dispose();
            part = Math.Clamp(selected, 0, trial.Segments - 1);
            var range = trial.Audition(part);
            parts.IsVisible = trial.Segments > 1;
            back.IsEnabled = part > 0;
            next.IsEnabled = part + 1 < trial.Segments;
            where.Text = $"{TimelineView.Clock(range.From, true)} – {TimelineView.Clock(range.To, true)}  ·  {part + 1}/{trial.Segments}";
        }
        back.Click += (_, _) => Part(part - 1);
        next.Click += (_, _) => Part(part + 1);
        void Reset()
        {
            loop.Dispose();
            trial = null;
            parts.IsVisible = false;
            scope.Text = local.IsChecked == true
                ? "Adds a local cut with 100 ms ramps. Existing automation stays in place. Undo with Ctrl+Z."
                : "Changes the entire selected clip or voice. Recheck the full mix after applying. Undo with Ctrl+Z.";
            a.IsEnabled = minus.IsEnabled = b.IsEnabled = apply.IsEnabled = false;
            b.Content = "Suggestion";
            findings.Text = targets.Length == 0 ? "No active clips here. Check the timeline for a gap." :
                "Choose a source to test. No settings have changed.";
            hint.Text = issue.Kind switch
            {
                MasterProblem.BassRise or MasterProblem.BassPhase => "Try the overlapping bass voices. A different bass swap beat can help.",
                MasterProblem.BassDrop => "Check where the outgoing bass ends and the next bass begins.",
                MasterProblem.Silence => "Check for deliberate rests or missing voices. A level cut cannot fill a gap.",
                MasterProblem.Click => "Check the loop seam and try a short crossfade.",
                MasterProblem.Level => "Compare the loudest voice or an insert near this level change.",
                _ => "Test inserts and overlapping voices first. Listen for changes to other parts too."
            };
        }
        Reset();
        choice.SelectionChanged += (_, _) => Reset();
        local.IsCheckedChanged += (_, _) => Reset();
        test.Click += async (_, _) =>
        {
            if ((uint)choice.SelectedIndex >= targets.Length) return;
            var target = targets[choice.SelectedIndex];
            Reset();
            test.IsEnabled = choice.IsEnabled = local.IsEnabled = false;
            findings.Text = "Checking original and muted audio…";
            hint.Text = "Checking the full warning and nearby audio in 0.5 dB steps down to −24 dB.";
            try
            {
                var progress = new Progress<double>(db =>
                {
                    if (!token.IsCancellationRequested && trial == null) findings.Text = $"Testing {db:0.0} dB…";
                });
                var result = await scan.Test(mix, issue, target, _document.Stems, token, local.IsChecked == true, progress);
                if (token.IsCancellationRequested) return;
                trial = result;
                if (result.EchoSource)
                    scope.Text = "This local cut affects the original passage feeding the echo and its repeats. Listen to both before applying.";
                Part(0);
                a.IsEnabled = minus.IsEnabled = b.IsEnabled = true;
                b.Content = $"{result.AdjustmentDb} dB";
                apply.IsEnabled = result.CanApply(mix);
                findings.Text = result.Before <= 0 ? "This warning did not repeat in the test window." :
                    result.Without < result.Before ? "Muting this source reduced the warning. It may contribute to the problem." :
                    "Muting this source did not reduce the warning. Check other layers or voices.";
                if (result.Improved)
                    hint.Text = (result.After <= 0
                        ? $"Smallest safe cut that cleared the warning here  ·  {result.AdjustmentDb} dB"
                        : $"Best partial improvement  ·  {result.AdjustmentDb} dB. The warning remains.") +
                        (apply.IsEnabled ? "  Listen before applying." : "  This source is locked.");
                else if (result.Before > 0)
                    hint.Text = "No safe improvement found. Cuts that introduced or worsened other warnings were excluded.";
                if (result.Cached) findings.Text += "  Reused verified test.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) findings.Text = ex.GetBaseException().Message; }
            finally { if (!token.IsCancellationRequested) test.IsEnabled = choice.IsEnabled = local.IsEnabled = true; }
        };
        void Hear(MixInspection? selected)
        {
            if (selected == null || trial == null) return;
            var range = trial.Audition(part);
            loop.Hear(selected, range.From, range.To, new ComparePoint(0, 0));
        }
        a.Click += (_, _) => Hear(trial?.Original);
        minus.Click += (_, _) => Hear(trial?.Muted);
        b.Click += (_, _) => Hear(trial?.Proposal);
        apply.Click += (_, _) => { if (apply.IsEnabled) dialog.Close(trial); };
        dialog.Closed += (_, _) => { cancel.Cancel(); loop.Dispose(); };
        return await dialog.ShowDialog<IssueTrial?>(owner);
    }
}
