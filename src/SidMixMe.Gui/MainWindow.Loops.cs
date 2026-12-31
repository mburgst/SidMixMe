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
        var list = new ListBox { Name = "LoopSuggestions", Height = Math.Min(154, ClientSize.Height - 345) };
        int[] tracks = [-1, .. Enumerable.Range(0, source.Tracks.Count).Where(i => i % 4 != 3)];
        var target = new ComboBox { Name = "LoopTarget", Width = 146,
            ItemsSource = tracks.Select(i => i < 0 ? "Whole tune" : $"SID {i / 4 + 1} · Voice {i % 4 + 1}").ToArray(),
            SelectedIndex = 0, IsEnabled = source.Loop is null && tracks.Length > 1 };
        int Track() => tracks[Math.Max(0, target.SelectedIndex)];
        int?[] fades = [null, 0, 1, 3, 5, 10];
        var fade = new ComboBox { Name = "LoopFade", Width = 141,
            ItemsSource = new[] { "Auto fade", "No fade", "Fade 1 ms", "Fade 3 ms", "Fade 5 ms", "Fade 10 ms" }, SelectedIndex = 0 };
        var refine = new Button { Content = "Refine PCM", IsEnabled = false };
        ToolTip.SetTip(refine, "Compare waveforms within ±5 ms. Both edges move together and the duration stays unchanged.");
        ToolTip.SetTip(target, "For a single oscillator, remove any existing whole-tune loop first.");
        LoopSeam? adjusted = null;
        TuneLoop? selected = null;
        int generation = 0;
        bool busy = false;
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
            play.IsEnabled = apply.IsEnabled = refine.IsEnabled = false;
            if (list.SelectedItem is not LoopSuggestion choice || repeats.SelectedIndex < 0) return;
            refine.IsEnabled = !busy;
            selected = (adjusted?.Loop ?? choice.Loop) with
                { Times = repeats.SelectedIndex + 2, CrossfadeMs = fades[Math.Max(0, fade.SelectedIndex)] };
            draft = source.Copy();
            move.IsEnabled = Track() < 0 && linked.Length > 0;
            if (Track() < 0) draft.SetLoop(selected);
            else
            {
                double until = selected.From + selected.Times * (selected.To - selected.From);
                if (until > draft.Out + 1e-6)
                {
                    status.Text = "Voice repeats must fit inside the tune. Choose fewer plays or an earlier loop.";
                    detail.Text = choice.Reason;
                    return;
                }
                draft.Tracks[Track()].Loop = new(selected.From, selected.To, until) { CrossfadeMs = selected.CrossfadeMs };
            }
            shift = MixPlan.EndOf(draft) - MixPlan.EndOf(source);
            detail.Text = $"{choice.Reason}  ·  Length change {shift:+0.##;-0.##;0} s";
            bool blocked = linked.Length < order.Count &&
                Math.Max(MixPlan.EndOf(draft), linked.Select(MixPlan.EndOf).DefaultIfEmpty().Max() +
                    (move.IsChecked == true ? shift : 0)) > order[linked.Length].Start;
            status.Text = adjusted is { } result
                ? $"PCM shift {result.Frames:+#;-#;0} samples · seam cost {result.Before:N0} → {result.After:N0}. Listen before applying."
                : Track() >= 0 ? "Only this oscillator repeats. Other voices keep playing." :
                blocked ? "Check the overlap before the next lock. Locked tunes stay in place." :
                "Hear seam loops the jump in isolation. Apply replaces any existing whole-tune loop.";
            play.IsEnabled = apply.IsEnabled = !busy;
        }
        session.Status = message =>
        {
            status.Text = message;
            if (!session.Active) play.Content = "Hear seam";
        };
        void ResetChoice() { generation++; adjusted = null; Update(); }
        list.SelectionChanged += (_, _) => ResetChoice();
        target.SelectionChanged += (_, _) => ResetChoice();
        fade.SelectionChanged += (_, _) => Update();
        refine.Click += async (_, _) =>
        {
            if (list.SelectedItem is not LoopSuggestion choice || busy) return;
            Stop();
            int current = generation, track = Track();
            refine.IsEnabled = play.IsEnabled = apply.IsEnabled = false;
            busy = true;
            status.Text = "Checking final voice and stereo samples…";
            try
            {
                Clip plain = TimelineView.Plain(source);
                plain.Out = plain.Length;
                plain.Semitones = source.Semitones;
                var sounds = await _document.Stems.FinalSounds([plain], null, token);
                var result = await Task.Run(() => LoopSeam.Refine(source, sounds[0].Sound!, choice.Loop, track, token), token);
                if (current != generation || token.IsCancellationRequested) return;
                adjusted = result;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    busy = false;
                    Update();
                    status.Text = ex.Message;
                }
            }
            finally
            {
                if (busy && !token.IsCancellationRequested) { busy = false; Update(); }
            }
        };
        repeats.SelectionChanged += (_, _) => Update();
        move.IsCheckedChanged += (_, _) => Update();
        play.Click += (_, _) =>
        {
            if (session.Active) { Stop(); return; }
            if (draft is null || selected is not { } loop || !play.IsEnabled) return;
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
            if (draft is null || selected is not { } loop || !apply.IsEnabled) return;
            if (revision != _document.Revision || !_document.Mix.Clips.Contains(clip))
            {
                status.Text = "The project changed. Reopen Loop assistant.";
                return;
            }
            Stop();
            _document.Edit(() =>
            {
                if (Track() >= 0)
                {
                    clip.Tracks[Track()].Loop = draft.Tracks[Track()].Loop;
                    return;
                }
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
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { target, fade, refine } },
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
