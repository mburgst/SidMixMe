using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async void GuidedAudioCheck()
    {
        if (_document.IsEditing || _document.Mix.Clips.Count == 0)
        {
            Say("Finish editing and add at least one tune to review the audio.");
            return;
        }

        var dialog = PanelWindow("Guided audio check", 670);
        var summary = new TextBlock { Name = "AudioCount", FontWeight = FontWeight.SemiBold };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 3, Height = 62,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { Name = "AudioStatus", TextWrapping = TextWrapping.Wrap, Height = 42 };
        var progress = new ProgressBar { Height = 5, Maximum = 1 };
        var list = new ListBox { Name = "AudioWarnings", Height = Math.Clamp(ClientSize.Height - 470, 100, 160) };
        list.ItemTemplate = new FuncDataTemplate<AudioReview>((row, _) => row == null ? null : new TextBlock
        {
            Text = $"{TimelineView.Clock(row.Issue.At, true)}   ·   {row.Status(_document.Mix)}   ·   {row.Issue.Description}",
            TextTrimming = TextTrimming.CharacterEllipsis
        }, false);
        var pending = new CheckBox { Content = "Hide reviewed", Name = "AudioPending", IsChecked = true };
        var mono = new CheckBox { Content = "Mono" };
        var play = new Button { Content = "Play through", Name = "AudioThrough" };
        var loop = new Button { Content = "Loop", Name = "AudioLoop" };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var skip = new Button { Content = "Skip" };
        var mark = new Button { Content = "Mark checked", Name = "AudioChecked" };
        var intentional = new Button { Content = "Intentional", Name = "AudioIntentional" };
        var reopen = new Button { Content = "Reopen", Name = "AudioReopen" };
        var fix = new Button { Content = "Diagnose…", Name = "AudioFix" };
        var rescan = new Button { Content = "Recheck mix" };
        var part = new Button { Content = "Next section", IsEnabled = false };
        ToolTip.SetTip(intentional, "Remember an intentional pause, jump or other deliberate choice in this project.");
        ToolTip.SetTip(play, "Hear each remaining passage once. Listening never marks a warning as checked.");
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 7, Children =
            {
                summary, progress, list, detail,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { play, loop, stop, skip, part, mono } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { mark, intentional, reopen, fix } },
                status, DialogButtons(dialog, "Close", pending, rescan)
            }
        };
        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        using var audio = new InspectionLoop(_document, stop, mono, message => status.Text = message);
        MixInspection? scan = null;
        Mix? copy = null;
        AudioReview[] all = [], visible = [];
        MixRange[] sections = [];
        int section = 0;
        bool busy = false, loading = false, through = false;
        long revision = _document.Revision;
        AudioReview? Selected() => visible.ElementAtOrDefault(list.SelectedIndex);
        bool Current() => !token.IsCancellationRequested && !_document.IsEditing && revision == _document.Revision;

        void Stop()
        {
            through = false;
            clock.Stop();
            audio.Stop();
        }

        void Controls()
        {
            var item = Selected();
            bool available = !busy && Current() && item != null && scan != null;
            var decision = item?.Status(_document.Mix) ?? ReviewDecision.Pending;
            list.IsEnabled = pending.IsEnabled = rescan.IsEnabled = !busy;
            mark.IsEnabled = available && decision != ReviewDecision.Checked;
            intentional.IsEnabled = available && decision != ReviewDecision.Intentional;
            reopen.IsEnabled = available && decision != ReviewDecision.Pending;
            play.IsEnabled = loop.IsEnabled = fix.IsEnabled = available;
            skip.IsEnabled = available && list.SelectedIndex + 1 < visible.Length;
            part.IsEnabled = available && sections.Length > 1;
            detail.Text = item == null ? "" : $"{item.Issue.Description}\n{scan!.Context(item.Issue.At)}";
            ToolTip.SetTip(detail, detail.Text);
        }

        void Select()
        {
            Stop();
            sections = Selected()?.Sections(scan!.Plan.Length) ?? [];
            section = 0;
            Controls();
        }

        void Populate(double at, string? retain = null)
        {
            var mix = _document.Mix;
            int open = all.Count(i => i.Status(mix) == ReviewDecision.Pending);
            summary.Text = $"{open} pending   ·   {all.Length - open} reviewed   ·   {all.Length} audio warnings";
            loading = true;
            visible = pending.IsChecked == true ? [.. all.Where(i => i.Status(mix) == ReviewDecision.Pending)] : all;
            // Use a fresh view when a decision changes with the filter off.
            // Avalonia creates controls only for rows in the viewport.
            list.ItemsSource = null;
            list.ItemsSource = visible;
            int found = Array.FindIndex(visible, i => i.Key == retain);
            if (found < 0) found = Array.FindIndex(visible, i => i.Issue.At >= at);
            list.SelectedIndex = visible.Length == 0 ? -1 : Math.Max(0, found);
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            loading = false;
            Select();
            status.Text = all.Length == 0 ? "No warnings in the measured mix." :
                visible.Length == 0 ? "All reviewed. Clear Hide reviewed to revisit a decision." :
                "Play through skips to the next warning. Only your decisions are saved.";
        }

        async Task Measure(double at = 0)
        {
            Stop();
            busy = true;
            revision = _document.Revision;
            all = visible = [];
            scan = null;
            list.ItemsSource = null;
            progress.Value = 0;
            summary.Text = "Checking the full mix…";
            status.Text = "Preparing audio…";
            Select();
            try
            {
                var snapshot = _document.Snapshot;
                copy = await Task.Run(() => Mix.FromJson(snapshot), token);
                IProgress<(string Step, double Progress)> reporter = new Progress<(string Step, double Progress)>(p =>
                {
                    if (token.IsCancellationRequested || !busy || scan != null) return;
                    status.Text = p.Step;
                    progress.Value = p.Progress;
                });
                var result = await MixExport.Inspect(copy, _document.Stems, (s, p) => reporter.Report((s, p)), token);
                var warnings = await Task.Run(() => result.Report.Issues.OrderBy(i => i.At).Select(i =>
                {
                    token.ThrowIfCancellationRequested();
                    return AudioReview.For(result, i);
                }).ToArray(), token);
                if (!Current()) { status.Text = "Mix changed. Choose Recheck mix."; return; }
                scan = result;
                all = warnings;
                Navigator.SetReport(result.Report, null, revision);
                progress.Value = 1;
                Populate(at);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { summary.Text = "Measurement failed"; status.Text = ex.GetBaseException().Message; }
            finally { busy = false; if (!token.IsCancellationRequested) Controls(); }
        }

        void Hear(bool advance)
        {
            Stop();
            if (!Current() || scan == null || sections.Length == 0 || busy) return;
            var range = sections[section];
            through = advance;
            status.Text = $"{(advance ? "Playing through" : "Looping")}   ·   {TimelineView.Clock(range.From, true)} – {TimelineView.Clock(range.To, true)}" +
                (sections.Length > 1 ? $"   ·   Section {section + 1}/{sections.Length}" : "");
            audio.Hear(scan, range.From, range.To);
            clock.Start();
        }
        void Next(bool start)
        {
            Stop();
            if (list.SelectedIndex + 1 >= visible.Length)
            {
                status.Text = "End of review. Unmarked warnings remain pending.";
                return;
            }
            list.SelectedIndex++;
            list.ScrollIntoView(list.SelectedIndex);
            if (start) Hear(true);
        }
        void Decide(ReviewDecision decision)
        {
            if (busy || !Current() || Selected() is not { } item || scan == null) return;
            bool resume = through;
            int index = list.SelectedIndex;
            string? next = index + 1 < visible.Length ? visible[index + 1].Key : null;
            Stop();
            _document.Edit(() => item.Decide(_document.Mix, decision), "Review audio warning");
            revision = _document.Revision;
            Navigator.SetReport(scan.Report, null, revision);
            bool advance = decision != ReviewDecision.Pending && (resume || pending.IsChecked == true);
            Populate(item.Issue.At, advance ? next : item.Key);
            if (resume && advance && next != null) Hear(true);
        }

        list.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            if (clock.IsEnabled) status.Text = "Stopped. Choose Play through or Loop to hear this warning.";
            Select();
        };
        list.DoubleTapped += (_, _) => Hear(false);
        pending.IsCheckedChanged += (_, _) => Populate(Selected()?.Issue.At ?? 0, Selected()?.Key);
        stop.Click += (_, _) => { Stop(); status.Text = "Stopped."; };
        play.Click += (_, _) => Hear(true);
        loop.Click += (_, _) => Hear(false);
        skip.Click += (_, _) => Next(through);
        part.Click += (_, _) => { section = (section + 1) % sections.Length; Hear(through); };
        mark.Click += (_, _) => Decide(ReviewDecision.Checked);
        intentional.Click += (_, _) => Decide(ReviewDecision.Intentional);
        reopen.Click += (_, _) => Decide(ReviewDecision.Pending);
        rescan.Click += async (_, _) => await Measure(Selected()?.Issue.At ?? 0);
        fix.Click += async (_, _) =>
        {
            if (busy || !Current() || scan == null || copy == null || Selected() is not { } item) return;
            Stop();
            var change = await DiagnoseAudio(dialog, scan, copy, item.Issue);
            if (change == null || token.IsCancellationRequested) return;
            if (!Current() || !change.CanApply(_document.Mix)) { status.Text = "Recheck the mix first."; return; }
            _document.Edit(() => change.Apply(_document.Mix), "Adjust level during audio review");
            await Measure(item.Issue.At);
        };
        clock.Tick += (_, _) =>
        {
            if (!Current() || !audio.CanContinue()) { Stop(); return; }
            if (!through || !audio.FinishedPass) return;
            if (++section < sections.Length) Hear(true);
            else { section = 0; Next(true); }
        };
        dialog.Closed += (_, _) => { cancel.Cancel(); Stop(); };
        var showing = dialog.ShowDialog(this);
        await Measure();
        await showing;
    }
}
