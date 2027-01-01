using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal void ShowDjEditor()
    {
        var pairs = Blend.Transitions(_document.Mix);
        var selected = _document.Selected;
        var chosen = pairs.FirstOrDefault(p => p.To == selected) ??
            pairs.FirstOrDefault(p => p.From == selected) ?? pairs.FirstOrDefault();
        if (chosen == null) { Say("Add two tunes to the timeline first."); return; }
        EditDjStyle(chosen);
    }

    private async void EditDjStyle(TransitionInfo pair)
    {
        var source = _document.Mix;
        if (!Blend.CanEdit(source, pair.From, pair.To)) { Say("Unlock both tunes and their handover first."); return; }
        long revision = _document.Revision;
        int left = source.Clips.IndexOf(pair.From), right = source.Clips.IndexOf(pair.To);
        var dialog = PanelWindow("DJ style editor", 766);
        using var session = new DraftLoop(_document);
        using var pending = new CancellationTokenSource();
        var token = pending.Token;
        var compare = new PreviewSwitch(session);
        var settings = _document.Options with { DjMix = true, MedianTempo = false };
        var current = pair.To.FadeIn?.Dj;
        var held = DjHeldParts.From(pair.From, pair.To);
        var header = new TextBlock
        {
            Text = $"{pair.From.Title}  →  {pair.To.Title}    ·    {current?.Style ?? "No DJ style yet"}",
            FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTip.SetTip(header, header.Text);
        var mode = new ComboBox { Name = "DjMode", ItemsSource = Enum.GetNames<DjMode>(), SelectedIndex = (int)settings.Mode, Width = 114 };
        var style = new ComboBox
        {
            Name = "DjStyle", ItemsSource = new[] { "Automatic" }.Concat(DjMix.Styles).ToArray(),
            SelectedIndex = 0, Width = 186
        };
        var bass = new CheckBox { Content = "Swap bass", IsChecked = held?.Locks.Bass == true || settings.SwapBass, IsEnabled = held?.Locks.Bass != true, Name = "DjSwap" };
        var protect = new CheckBox { Content = "Lock this pair", Name = "DjProtect" };
        var keep = new CheckBox { Content = "Keep part", Name = "DjKeep", IsEnabled = false };
        var release = new Button { Content = "Release parts", Name = "DjRelease", IsEnabled = held != null };
        ToolTip.SetTip(keep, "Keep the selected part on Regenerate. A voice includes its fader, entry and loop. Both bass voices and EQ move together.");
        ToolTip.SetTip(release, "Release all parts. The current handover stays in place until you regenerate.");
        var regenerate = new Button { Content = "Regenerate" };
        var retry = new Button { Content = "Retry audio" };
        var project = new Button { Content = "Set project mode" };
        var use = new Button { Content = "Apply", Classes = { "accent" }, IsEnabled = false };
        var first = new Button { Content = "A · Current" };
        var second = new Button { Content = "B · Draft" };
        var stop = new Button { Content = "Stop" };
        var prev = new Button { Content = "‹ Previous", Name = "DjPrev", IsEnabled = false };
        var next = new Button { Content = "Next ›", Name = "DjNext", IsEnabled = false };
        var count = new TextBlock { Name = "DjRank", MinWidth = 34, VerticalAlignment = VerticalAlignment.Center };
        var voice = new ComboBox { Name = "DjPart", MinWidth = 142, IsEnabled = false };
        var length = new ComboBox { Name = "DjLength", Width = 85, IsEnabled = false };
        var mute = new CheckBox { Content = "Mute in B", Name = "DjMute", IsEnabled = false };
        var mono = new CheckBox { Content = "Mono", Name = "DjMono" };
        var check = new Button { Content = "Check in mix…", Name = "DjCheck", IsEnabled = false };
        var reset = new Button { Content = "Reset part", Name = "DjReset", IsEnabled = false };
        var events = new Button { Content = "Events…", Name = "DjEventsOpen", IsEnabled = false };
        var assess = new Button { Content = "Re-evaluate", Name = "DjEvaluate", IsEnabled = false };
        ToolTip.SetTip(events, "Find the lead, bass, loops and answers. Hear one event with all tracks or only its voices.");
        ToolTip.SetTip(assess, "Estimate this edit and compare stereo penalties without regenerating the handover.");
        TextBlock Text(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) };
        var reason = Text("DjReason");
        var details = Text("DjDetails");
        var note = Text("DjStatus");
        var graph = new DjStyleGraph { Name = "DjGraph", Height = 96 };
        ToolTip.SetTip(graph, "Drag the bass or a loop handle. The blue phrase repeats in violet. Drag the green handle for its length. Hold Shift to snap to bars.");
        ToolTip.SetTip(mute, "Mute this voice while listening to B. Preview mutes are never saved.");
        ToolTip.SetTip(reset, "Restore the generated bass handover or selected loop and clear its preview mute.");
        ToolTip.SetTip(count, "Use Left and Right for the three highest ranked eligible takes. Regenerate to include stereo measurements.");
        ToolTip.SetTip(check, "Compare all available takes in context with the original mix. Preview mutes are excluded.");
        session.Status = text => note.Text = text;
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var control in controls) row.Children.Add(control);
            return row;
        }
        var grid = new StackPanel { Spacing = 7, Margin = new Thickness(14) };
        var proof = new TextBlock { Name = "DjProof", VerticalAlignment = VerticalAlignment.Center, Foreground = Brush.Parse(Colours.Accent) };
        grid.Children.Add(header);
        grid.Children.Add(Row(new TextBlock { Text = "Project", VerticalAlignment = VerticalAlignment.Center }, mode, project, protect, keep, release));
        grid.Children.Add(Row(style, bass, regenerate, retry, events, assess));
        grid.Children.Add(Row(prev, count, next, proof));
        grid.Children.Add(reason);
        grid.Children.Add(graph);
        grid.Children.Add(Row(voice, new TextBlock { Text = "Beats", VerticalAlignment = VerticalAlignment.Center }, length, mute, reset, check));
        grid.Children.Add(details);
        grid.Children.Add(Row(first, second, stop, compare.Controls, mono));
        grid.Children.Add(note);
        grid.Children.Add(DialogButtons(dialog, "Cancel", use));
        dialog.Content = new ScrollViewer { Content = grid };
        ToolTip.SetTip(regenerate, "Compare just these two tunes again, including their rendered audio. Select Automatic for all eligible styles.");
        ToolTip.SetTip(project, "Save this DJ Mix mode for future planning. Leave the current timeline unchanged.");
        ToolTip.SetTip(use, "Apply the proposed handover and the selected project mode together in one undo step.");
        ToolTip.SetTip(mode, "Classic favours smooth phrases. Club varies rhythm and bass. Creative favours gated fills and pitched layers.");
        List<DjAlternative> choices = [];
        DjAlternative? draft = null;
        List<(string Title, bool Incoming, int Track)> parts = [];
        bool syncing = false;
        int selected = 0;
        DjPreview? audio = null;
        AutoMixOptions Options() => settings with { Mode = (DjMode)Math.Max(0, mode.SelectedIndex) };
        bool Valid() => _document.Mix == source && _document.Revision == revision &&
            !_document.IsEditing && Blend.CanEdit(source, pair.From, pair.To);

        CancellationTokenSource? active = null;
        async void Refresh()
        {
            if (token.IsCancellationRequested) return;
            active?.Cancel();
            using var attempt = active = CancellationTokenSource.CreateLinkedTokenSource(token);
            try { await Update(attempt.Token); }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
            catch (Exception ex) { if (!attempt.IsCancellationRequested) note.Text = ex.Message; }
            finally
            {
                if (active == attempt)
                {
                    active = null;
                    release.IsEnabled = held != null;
                }
            }
        }

        async Task Update(CancellationToken cancel)
        {
            draft = null;
            choices.Clear();
            count.Text = proof.Text = reason.Text = details.Text = "";
            second.IsEnabled = use.IsEnabled = next.IsEnabled = prev.IsEnabled = false;
            keep.IsEnabled = release.IsEnabled = length.IsEnabled = mute.IsEnabled = reset.IsEnabled = voice.IsEnabled = check.IsEnabled = events.IsEnabled = assess.IsEnabled = false;
            graph.Show(pair.From, pair.To, null);
            if (!Valid()) { note.Text = "The project changed. Reopen this editor."; return; }
            var options = Options();
            string? forced = style.SelectedIndex > 0 ? style.SelectedItem as string : null;
            var blend = options.Blend with
            {
                Style = forced, Tempo = pair.To.Speed == 1 ? MixTempo.Own : MixTempo.Kept, SwapBass = bass.IsChecked == true,
                Bars = held?.Bars ?? Math.Max(4, pair.To.FadeIn?.Automatic?.Bars ?? options.Bars), Preview = audio, Cancel = cancel
            };
            var mix = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain, Options = options };
            note.Text = "Scoring this handover…";
            var locks = held;
            var ranked = await Task.Run(() => DjReview.Choices(mix, left, right, blend, locks), cancel);
            if (cancel.IsCancellationRequested || !Valid()) return;
            choices = ranked;
            if (choices.Count == 0)
            {
                if (session.Active && (compare.HearingB || session.Alternating)) session.Stop();
                reason.Text = DjMix.Purpose(forced ?? current?.Style ?? "");
                details.Text = forced == "Bass Exchange" && !blend.SwapBass ? "Turn on Swap bass to choose Bass Exchange." :
                    "Needs compatible measured phrases, a steady grid, room for four bars and free voice loops. Manual curves and protected notes stay intact.";
                note.Text = pair.From.Analysis == null || pair.To.Analysis == null
                    ? "Missing analysis. Check the SID files and use Retry audio." : "Showing current transition.";
                if (held != null) note.Text = "No compatible take with the kept parts. Choose another style or release the parts.";
                return;
            }
            SelectTake(0);
        }

        void SelectTake(int index)
        {
            if (choices.Count == 0) return;
            selected = (index + choices.Count) % choices.Count;
            draft = choices[selected];
            var choice = draft.Choice;
            count.Text = $"{selected + 1} / {choices.Count}";
            prev.IsEnabled = next.IsEnabled = choices.Count > 1;
            use.IsEnabled = second.IsEnabled = check.IsEnabled = voice.IsEnabled = events.IsEnabled = assess.IsEnabled = true;
            graph.Show(draft.Left, draft.Right, draft);
            string comparison = draft.Comparison(choices);
            reason.Text = $"{choice.Style}   ·   {DjMix.Purpose(choice.Style)}" +
                (comparison.Length > 0 ? $"   {comparison}" : "");
            var from = TempoReading.At(draft.Left, draft.Exit.From);
            var to = TempoReading.At(draft.Right, draft.Entry.To);
            details.Text = $"{draft.Beats / 4} bars   ·   Out {TimelineView.Clock(draft.Exit.From, true)}   ·   In {TimelineView.Clock(draft.Entry.From, true)}" +
                $"   ·   {choice.Tempo}   ·   {from.Current:0.#} → {to.Current:0.#} BPM";
            // Retain the selected voice across regeneration and comparison,
            // even if the new take adds or removes the bass swap row.
            int previous = voice.SelectedIndex;
            var focus = (uint)previous < parts.Count ? parts[previous] : default;
            parts.Clear();
            if (choice.BassAt != null) parts.Add(("Bass swap", false, -1));
            void AddVoices(Clip clip, bool incoming)
            {
                foreach (var (i, track) in clip.Tracks.Index())
                    if (i % SidMixMe.Mixing.Clip.TracksPerChip != 3)
                    {
                        int number = i - i / 4 + 1;
                        string hint = incoming && number == choice.Guide ? " · lead" :
                            track.Loop?.Dj == true && !incoming ? " · loop" : "";
                        parts.Add(($"{(incoming ? "In" : "Out")} · V{number}{hint}", incoming, i));
                    }
            }
            AddVoices(draft.Left, false);
            AddVoices(draft.Right, true);
            syncing = true;
            voice.ItemsSource = parts.Select(p => p.Title).ToArray();
            voice.SelectedIndex = focus.Title == null ? 0 : Math.Max(0,
                parts.FindIndex(p => p.Incoming == focus.Incoming && p.Track == focus.Track));
            syncing = false;
            note.Text = held == null
                ? "Drag bass or loop handles to a beat. Shift snaps to bars. Green sets the loop length."
                : "Kept parts stay on the same phrases during regeneration. Release parts to try new cues.";
            Edited();
        }

        void ShowPart()
        {
            if (syncing || draft == null || (uint)voice.SelectedIndex >= parts.Count) return;
            var (_, incoming, track) = parts[voice.SelectedIndex];
            graph.FocusTrack = incoming ? -2 : track;
            graph.InvalidateVisual();
            syncing = true;
            keep.IsEnabled = true;
            keep.IsChecked = draft.Held(incoming, track);
            bass.IsEnabled = held?.Locks.Bass != true;
            mute.IsEnabled = track >= 0;
            mute.IsChecked = draft.Muted(incoming, track);
            length.IsEnabled = false;
            length.ItemsSource = null;
            if (!incoming && track >= 0 && draft.Left.Tracks[track].Loop is { Dj: true } loop)
            {
                int max = (int)Math.Floor((draft.Position(loop.Until) - draft.Position(loop.From)) * draft.Beats + 1e-6) - 1;
                if (max > 0)
                {
                    length.IsEnabled = true;
                    length.ItemsSource = Enumerable.Range(1, max).ToArray();
                    length.SelectedIndex = Math.Clamp((int)Math.Round((draft.Position(loop.To) - draft.Position(loop.From)) * draft.Beats) - 1, 0, max - 1);
                }
            }
            length.IsEnabled &= keep.IsChecked != true;
            reset.IsEnabled = (track == -1 && keep.IsChecked != true) || length.IsEnabled || mute.IsChecked == true;
            syncing = false;
        }

        // A part is kept from the selected version. Other finalists do not
        // contain that edit, so retire them until scoring the new constraints.
        void PartsChanged()
        {
            if (draft == null)
            {
                held = null;
                bass.IsEnabled = true;
                Refresh();
                return;
            }
            held = DjHeldParts.From(draft.Left, draft.Right);
            release.IsEnabled = held != null;
            choices = [draft];
            SelectTake(0);
            note.Text = held == null ? "Parts released. Regenerate to compare new takes." :
                "Regenerate to compare new takes with the kept parts. Apply saves your selections.";
        }
        keep.IsCheckedChanged += (_, _) =>
        {
            if (syncing || draft == null || voice.SelectedIndex < 0) return;
            var part = parts[voice.SelectedIndex];
            draft.Keep(part.Incoming, part.Track, keep.IsChecked == true);
            PartsChanged();
        };
        release.Click += (_, _) =>
        {
            draft?.SetLocks(null);
            PartsChanged();
        };

        void Edited()
        {
            if (draft is null) return;
            ShowPart();
            string basis = draft.Choice.MissingAudio ? "Audio unavailable · patterns" :
                draft.Cost is double cost ? $"{draft.Choice.Previews} stereo trials · audio penalty {cost:0.00}" :
                "Pattern ranking · Regenerate for audio scoring";
            proof.Text = draft.Edited ? "Edited · Re-evaluate to check this version" : basis;
            if (draft.HasMutes) proof.Text += "  ·  Muted in B";
            ToolTip.SetTip(proof, $"Original ranking score {draft.Score:0.00}. Lower audio penalties favour steadier bass and level, fewer clicks and varied phrases.");
            if (session.Active && (compare.HearingB || session.Alternating)) Listen(compare.HearingB);
        }

        void Listen(bool edited)
        {
            var span = ReviewRange(pair, 2, 2);
            PreviewSwitch.Region? proposed = null;
            if (draft != null)
            {
                var preview = draft.Preview();
                var a = preview.Clips.Single(c => c.Id == draft.Left.Id);
                var b = preview.Clips.Single(c => c.Id == draft.Right.Id);
                var range = ReviewRange(pair with { From = a, To = b }, 2, 2);
                proposed = new(preview, range.From, range.To, b);
            }
            compare.Play(edited, new(source, span.From, span.To, pair.To), proposed);
        }

        async Task Regenerate(bool repair)
        {
            if (token.IsCancellationRequested || !Valid()) return;
            active?.Cancel();
            regenerate.IsEnabled = retry.IsEnabled = project.IsEnabled = false;
            session.Stop();
            note.Text = "Preparing this pair…";
            try
            {
                if (repair)
                {
                    _document.Stems.RetryFailed();
                    await _document.RetryDj(pair.From).WaitAsync(token);
                    await _document.RetryDj(pair.To).WaitAsync(token);
                }
                var clips = new[] { pair.From.Copy(), pair.To.Copy() };
                foreach (var clip in clips) clip.Id = clip.SourceId ?? clip.Id;
                audio = await DjPreview.Prepare(_document.Stems, clips, null, token);
                if (!token.IsCancellationRequested) Refresh();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) note.Text = ex.Message; }
            finally { regenerate.IsEnabled = retry.IsEnabled = project.IsEnabled = true; }
        }
        project.Click += (_, _) =>
        {
            if (!Valid()) return;
            _document.SetOptions(Options());
            dialog.Close();
        };
        style.SelectionChanged += (_, _) => Refresh();
        mode.SelectionChanged += (_, _) => Refresh();
        bass.IsCheckedChanged += (_, _) => Refresh();
        regenerate.Click += async (_, _) => await Regenerate(false);
        retry.Click += async (_, _) => await Regenerate(true);
        first.Click += (_, _) => Listen(false);
        prev.Click += (_, _) => SelectTake(selected - 1);
        next.Click += (_, _) => SelectTake(selected + 1);
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right) || choices.Count < 2 || e.KeyModifiers != KeyModifiers.None ||
                style.IsDropDownOpen || mode.IsDropDownOpen || voice.IsDropDownOpen || length.IsDropDownOpen) return;
            SelectTake(selected + (e.Key == Key.Right ? 1 : -1));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        mono.IsCheckedChanged += (_, _) => session.Mono = mono.IsChecked == true;
        async Task Details(bool evaluate)
        {
            if (draft == null || !Valid()) return;
            session.Stop();
            var chosen = draft;
            await ShowDjEvents(dialog, chosen, evaluate, caption =>
            {
                if (draft == chosen && !token.IsCancellationRequested)
                    proof.Text = caption + (chosen.HasMutes ? " · Muted in B" : "");
            });
        }
        events.Click += async (_, _) => await Details(false);
        assess.Click += async (_, _) => await Details(true);
        check.Click += (_, _) =>
        {
            if (draft == null || !Valid()) return;
            session.Stop();
            ShowDjContext(dialog, source, pair.To, choices, selected, index =>
            {
                if (Valid() && index < choices.Count) SelectTake(index);
            });
        };
        graph.Picked = track => voice.SelectedIndex = parts.FindIndex(p => !p.Incoming && p.Track == track);
        graph.Changed = Edited;
        voice.SelectionChanged += (_, _) => ShowPart();
        length.SelectionChanged += (_, _) =>
        {
            if (syncing || draft == null || length.SelectedItem is not int beats || voice.SelectedIndex < 0) return;
            draft.Length(parts[voice.SelectedIndex].Track, beats);
            Edited();
        };
        mute.IsCheckedChanged += (_, _) =>
        {
            if (syncing || draft == null || voice.SelectedIndex < 0) return;
            var part = parts[voice.SelectedIndex];
            draft.Mute(part.Incoming, part.Track, mute.IsChecked == true);
            Edited();
        };
        reset.Click += (_, _) =>
        {
            if (draft == null || voice.SelectedIndex < 0) return;
            var part = parts[voice.SelectedIndex];
            if (part.Track == -1) draft.ResetBass();
            else
            {
                if (!part.Incoming) draft.ResetLoop(part.Track);
                draft.Mute(part.Incoming, part.Track, false);
            }
            Edited();
        };
        second.Click += (_, _) => Listen(true);
        stop.Click += (_, _) => session.Stop();
        use.Click += (_, _) =>
        {
            if (draft is not { } take || !Valid()) return;
            session.Stop();
            if (protect.IsChecked == true) take.Right.LockTransition = true;
            _document.Edit(() =>
            {
                source.Options = take.Mix.Options;
                var previous = source.Clips;
                source.Clips = take.Mix.Clips;
                source.FollowMarkers(previous);
            }, "DJ style");
            _document.Select(take.Right);
            Timeline.Reveal(take.Right);
            dialog.Close();
        };
        dialog.Closed += (_, _) => pending.Cancel();
        Refresh();
        await dialog.ShowDialog(this);
        Prioritize();
    }
}
