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
    internal static (double From, double To) ReviewRange(TransitionInfo pair, int lead, int tail)
    {
        Clip incoming = pair.To;
        double start = incoming.FadeIn is { } entry ? MixDocument.PlaceOf(incoming, entry.From) : incoming.Start;
        double end = incoming.FadeIn is { } fade ? MixDocument.PlaceOf(incoming, fade.To) : start;
        // A missing transition should include the actual silence between the tunes.
        start = Math.Min(start, MixPlan.EndOf(pair.From));
        return (Math.Max(0, start - lead), Math.Min(MixPlan.EndOf(incoming), end + tail));
    }

    private async void GuidedCheck()
    {
        var dialog = PanelWindow("Guided check", 640);
        using var session = new DraftLoop(_document);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        var pairs = new List<TransitionInfo>();
        var report = new TextBlock { FontWeight = FontWeight.SemiBold };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38, Name = "ReviewReason" };
        var clock = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 290, VerticalAlignment = VerticalAlignment.Center };
        var progress = new ProgressBar { Height = 5, Maximum = 1 };
        var problems = new CheckBox { Content = "Warnings only", Name = "ReviewWarnings" };
        var pending = new CheckBox { Content = "Hide checked", Name = "HideChecked" };
        var list = new ComboBox { Name = "ReviewPair", HorizontalAlignment = HorizontalAlignment.Stretch };
        var play = new Button { Content = "Play through", Name = "ReviewPlay", Classes = { "accent" } };
        var back = new Button { Content = "Previous" };
        var skip = new Button { Content = "Skip" };
        var edit = new Button { Content = "Edit…" };
        var assist = new Button { Content = "Compare…" };
        var confirm = new Button { Content = "Mark checked", Name = "ApproveTransition" };
        int[] seconds = [1, 2, 4, 8, 12, 16];
        ComboBox MarginChoice(string name) => new()
        {
            Name = name, Width = 85,
            ItemsSource = seconds.Select(n => $"{n} s").ToArray(), SelectedIndex = 2
        };
        var lead = MarginChoice("ReviewBefore");
        var tail = MarginChoice("ReviewAfter");
        bool filling = false;
        (double From, double To) span = default;
        TransitionInfo? Current() => pairs.ElementAtOrDefault(list.SelectedIndex);
        session.Status = message =>
        {
            clock.Text = message;
            if (!session.Active) play.Content = "Play through";
        };
        void Stop()
        {
            session.Stop();
            play.Content = "Play through";
            progress.Value = 0;
        }
        void SelectPair(bool start)
        {
            Stop();
            int i = list.SelectedIndex;
            var pair = Current();
            list.IsEnabled = play.IsEnabled = confirm.IsEnabled = skip.IsEnabled = pair is not null;
            back.IsEnabled = i > 0;
            assist.IsEnabled = edit.IsEnabled = pair is not null && Blend.CanEdit(_document.Mix, pair.From, pair.To);
            if (pair is null)
            {
                detail.Text = "No transitions match these filters.";
                clock.Text = "";
                return;
            }
            bool approved = TransitionReview.Approved(_document.Mix, pair);
            confirm.Content = approved ? "Reopen" : "Mark checked";
            var score = AutoMix.Rate(pair, _document.Options);
            detail.Text = $"{(approved ? "Checked  ·  " : "")}{score.Score}/100  ·  {pair.Reason ?? score.Reason}";
            detail.Foreground = Brush.Parse(pair.HasIssue ? Colours.Warning : Colours.Text);
            span = ReviewRange(pair, seconds[lead.SelectedIndex], seconds[tail.SelectedIndex]);
            clock.Text = $"{TimelineView.Clock(span.From, true)} – {TimelineView.Clock(span.To, true)}";
            if (!start) return;
            _document.Select(pair.To);
            Timeline.Reveal(pair.To);
            session.Start(_document.Mix, span.From, span.To);
            if (session.Active) play.Content = "Stop";
        }
        void Fill(int index = 0)
        {
            Stop();
            filling = true;
            pairs.Clear();
            var labels = new List<string>();
            var all = Blend.Transitions(_document.Mix);
            int done = 0;
            foreach (var (number, pair) in all.Index())
            {
                bool approved = TransitionReview.Approved(_document.Mix, pair);
                if (approved) done++;
                if ((problems.IsChecked == true && !pair.HasIssue) || (pending.IsChecked == true && approved)) continue;
                pairs.Add(pair);
                labels.Add($"{number + 1}. {(approved ? "✓ " : "")}{(pair.HasIssue ? "! " : "")}{pair.From.Title}  →  {pair.To.Title}");
            }
            report.Text = $"{done} of {all.Count} checked  ·  {pairs.Count} shown";
            list.ItemsSource = labels;
            list.SelectedIndex = Math.Min(index, pairs.Count - 1);
            filling = false;
            SelectPair(false);
        }
        void Advance(bool resume)
        {
            if (list.SelectedIndex + 1 < pairs.Count)
            {
                filling = true;
                list.SelectedIndex++;
                filling = false;
                SelectPair(resume);
            }
            else
            {
                Stop();
                clock.Text = "End of review.";
            }
        }
        timer.Tick += (_, _) =>
        {
            if (!session.Active || !session.Ready) return;
            if (session.Wrapped) { Advance(true); return; }
            double at = _document.Monitor.Position;
            progress.Value = Math.Clamp((at - span.From) / Math.Max(0.05, span.To - span.From), 0, 1);
            clock.Text = $"{TimelineView.Clock(at, true)}  /  {TimelineView.Clock(span.To, true)}";
        };
        list.SelectionChanged += (_, _) => { if (!filling) SelectPair(session.Active); };
        problems.IsCheckedChanged += (_, _) => Fill();
        pending.IsCheckedChanged += (_, _) => Fill();
        foreach (var box in new[] { lead, tail })
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) SelectPair(session.Active); };
        play.Click += (_, _) => { if (session.Active) Stop(); else SelectPair(true); };
        back.Click += (_, _) => { if (list.SelectedIndex > 0) list.SelectedIndex--; };
        skip.Click += (_, _) => Advance(session.Active);
        confirm.Click += (_, _) =>
        {
            if (Current() is not { } pair) return;
            bool approve = !TransitionReview.Approved(_document.Mix, pair);
            bool playing = session.Active;
            int index = list.SelectedIndex;
            Stop();
            _document.Edit(() => TransitionReview.Set(_document.Mix, pair, approve),
                approve ? "Mark transition checked" : "Reopen transition");
            Fill(index);
            if (!approve) return;
            if (pending.IsChecked != true) Advance(playing);
            else if (index < pairs.Count) SelectPair(playing);
        };
        edit.Click += async (_, _) =>
        {
            if (Current() is not { } pair || !Blend.CanEdit(_document.Mix, pair.From, pair.To)) return;
            Stop();
            int index = list.SelectedIndex;
            var editor = new TransitionWindow(_document, pair, ClientSize);
            await editor.ShowDialog(dialog);
            if (dialog.IsVisible) Fill(index);
        };
        assist.Click += async (_, _) =>
        {
            if (Current() is not { } pair) return;
            Stop();
            int index = list.SelectedIndex;
            await CompareTransitions(pair, dialog);
            if (dialog.IsVisible) Fill(index);
        };
        var buttons = DialogButtons(dialog, "Close", back, play, skip, edit, confirm);
        foreach (var button in buttons.Children.OfType<Button>()) button.Padding = new Thickness(9, 6);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 12, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children =
                    { new Border { VerticalAlignment = VerticalAlignment.Center, Child = report }, problems, pending } },
                list, detail,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children =
                    { new TextBlock { Text = "Before", VerticalAlignment = VerticalAlignment.Center }, lead,
                      new TextBlock { Text = "After", VerticalAlignment = VerticalAlignment.Center }, tail, assist, clock } },
                progress, buttons
            }
        };
        Fill();
        timer.Start();
        try { await dialog.ShowDialog(this); }
        finally { timer.Stop(); Stop(); Prioritize(); }
    }
}
