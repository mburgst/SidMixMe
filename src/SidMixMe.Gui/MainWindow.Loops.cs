using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async void LoopAssistant(Clip clip, double cursor)
    {
        if (Blend.Protected(_document.Mix).Contains(clip))
        {
            Say("Unlock this tune and its transitions before adding a loop.");
            return;
        }

        long revision = _document.Revision;
        var source = clip.Copy();
        double focus = MixDocument.PositionIn(source, cursor) ?? source.In;
        var dialog = PanelWindow("Loop assistant", 612);
        using var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        using var session = new DraftLoop(_document);
        var list = new ListBox { Name = "LoopSuggestions", Height = Math.Min(163, ClientSize.Height - 310) };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var status = new TextBlock { Text = "Comparing beats and SID registers…", TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var play = new Button { Content = "Hear seam", IsEnabled = false };
        var apply = new Button { Content = "Apply", IsEnabled = false, IsDefault = true, Classes = { "accent" } };
        var repeats = new ComboBox { Name = "LoopPlays", ItemsSource = Enumerable.Range(2, 15).Select(n => $"Play {n} times").ToArray(),
            SelectedIndex = 0, Width = 140 };
        var order = _document.Mix.Clips.OrderBy(c => c.Start).SkipWhile(c => c != clip).Skip(1).ToList();
        var locked = Blend.Protected(_document.Mix);
        var linked = order.TakeWhile(c => !locked.Contains(c)).ToArray();
        var tail = new TimelineBlock(_document.Mix, linked);
        var move = new CheckBox { Content = "Shift following tunes", IsChecked = linked.Length > 0, IsEnabled = linked.Length > 0 };
        ToolTip.SetTip(move, "Keep the timing of the next transition. Shifting stops before the next lock.");
        Clip? draft = null;
        double shift = 0;

        void Stop()
        {
            session.Stop();
            play.Content = "Hear seam";
        }
        void Update()
        {
            Stop();
            play.IsEnabled = apply.IsEnabled = false;
            if (list.SelectedItem is not LoopSuggestion choice || repeats.SelectedIndex < 0) return;
            draft = source.Copy();
            draft.SetLoop(choice.Loop with { Times = repeats.SelectedIndex + 2 });
            shift = MixPlan.EndOf(draft) - MixPlan.EndOf(source);
            detail.Text = $"{choice.Reason}  ·  Length change {shift:+0.##;-0.##;0} s";
            bool blocked = linked.Length < order.Count &&
                Math.Max(MixPlan.EndOf(draft), linked.Select(MixPlan.EndOf).DefaultIfEmpty().Max() +
                    (move.IsChecked == true ? shift : 0)) > order[linked.Length].Start;
            status.Text = blocked ? "Check the overlap before the next lock. Locked tunes stay in place." :
                "Hear seam loops the jump in isolation. Apply replaces any existing whole-tune loop.";
            play.IsEnabled = true;
            apply.IsEnabled = true;
        }
        session.Status = message =>
        {
            status.Text = message;
            if (!session.Active) play.Content = "Hear seam";
        };
        list.SelectionChanged += (_, _) => Update();
        repeats.SelectionChanged += (_, _) => Update();
        move.IsCheckedChanged += (_, _) => Update();
        play.Click += (_, _) =>
        {
            if (session.Active) { Stop(); return; }
            if (draft?.Loop is not { } loop) return;
            double jump = MixDocument.PlaceOf(draft, loop.To);
            double edge = Math.Min(2, Math.Min(jump - MixDocument.PlaceOf(draft, loop.From),
                MixDocument.PlaceOf(draft, loop.To + loop.To - loop.From) - jump));
            var audition = draft.Copy();
            audition.Mute = false;
            session.Start(new Mix { Gain = _document.Mix.Gain, Clips = [audition] }, jump - edge, jump + edge);
            if (session.Active) play.Content = "Stop";
        };
        apply.Click += (_, _) =>
        {
            if (draft?.Loop is not { } loop) return;
            if (revision != _document.Revision || !_document.Mix.Clips.Contains(clip))
            {
                status.Text = "The project changed. Reopen Loop assistant.";
                return;
            }
            Stop();
            _document.Edit(() =>
            {
                clip.SetLoop(loop);
                if (move.IsChecked == true)
                {
                    tail.Translate(shift, 0);
                    tail.KeepReviews(_document.Mix);
                }
            }, "Apply loop");
            dialog.Close();
        };
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(14), Spacing = 8,
                Children =
                {
                    new TextBlock { Text = source.Title, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = "Estimated fit  ·  Length  ·  Start in original tune  ·  Time per repeat" },
                    list, detail, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { repeats, move } },
                    status, DialogButtons(dialog, "Cancel", play, apply)
                }
            }
        };
        async Task Populate()
        {
            try
            {
                var results = await Task.Run(async () =>
                {
                    var recording = await _document.Stems.Record(source.File, source.Song, source.Length).WaitAsync(token);
                    return LoopFinder.Find(source, recording, focus, token);
                }, token);
                if (token.IsCancellationRequested) return;
                list.ItemsSource = results;
                if (results.Length > 0) list.SelectedIndex = 0;
                else status.Text = "No complete two-bar passage. Check the beat grid or extend the trim.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) status.Text = ex.Message; }
        }
        var pending = Populate();
        await dialog.ShowDialog(this);
        cancel.Cancel();
        await pending;
    }
}
