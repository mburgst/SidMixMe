using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async void MeasureNavigator()
    {
        if (_document.IsEditing || _document.Mix.Clips.Count == 0)
        {
            Say("Finish editing and add at least one tune to measure the mix.");
            return;
        }

        Navigator.Switch(NavigatorMode.AudioCheck);
        long revision = _document.Revision;
        var mix = _document.Mix;
        var copy = new Mix { Clips = [.. mix.Clips.Select(c => c.Copy())], Gain = mix.Gain };
        var dialog = PanelWindow("Audio Check", 490);
        var status = new TextBlock { Text = "Preparing the full mix…", TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressBar { Height = 6, Maximum = 1 };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12, Children =
            {
                status, progress,
                new TextBlock { Text = "Checking the final stereo signal including effects and limiting. Double-click a warning in the navigator to loop it.", TextWrapping = TextWrapping.Wrap },
                DialogButtons(dialog, "Cancel")
            }
        };
        using var cancel = new CancellationTokenSource();
        dialog.Closed += (_, _) => cancel.Cancel();
        var token = cancel.Token;
        _ = dialog.ShowDialog(this);
        IProgress<(string Step, double Value)> reporter = new Progress<(string Step, double Value)>(p =>
        {
            if (token.IsCancellationRequested) return;
            status.Text = $"{p.Step}  ·  {p.Value:P0}";
            progress.Value = p.Value;
        });
        try
        {
            var (report, _) = await MixExport.Check(copy, _document.Stems,
                (step, value) => reporter.Report((step, value)), token);
            token.ThrowIfCancellationRequested();
            if (_document.IsEditing || _document.Mix != mix || _document.Revision != revision)
            {
                Say("Mix changed. Measure again.");
                return;
            }
            Navigator.SetReport(report, null, revision);
            Say($"Audio Check  ·  {report.Issues.Count} warnings  ·  Red peaks, orange level, violet silence, blue stereo  ·  Double-click to loop");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Say(ex.GetBaseException().Message); }
        finally { if (dialog.IsVisible) dialog.Close(); }
    }

    private void LoopMeasuredIssue(MasterIssue issue)
    {
        if (_document.IsEditing || !Navigator.Measured) return;
        double from = Math.Max(0, issue.At - 1.5);
        var player = _document.Player;
        double to = Math.Min(player.Plan.Length, issue.At + Math.Max(0.25, issue.Duration) + 1.5);
        if (to - from < 0.05) { Say("Passage unavailable. Measure again."); return; }
        if (_document.Monitor == player)
        {
            _document.Stems.Audition(null);
            _cursor = from;
            ShowCursor();
            Prioritize();
            player.PlayLoop(from, to);
        }
        else _document.Monitor.PlayLoop(from, to, player.Plan);
        Say($"Loop  ·  {TimelineView.Clock(issue.At, true)}  ·  {issue.Description}  ·  Stop to finish");
    }
}
