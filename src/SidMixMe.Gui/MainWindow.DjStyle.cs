using Avalonia;
using Avalonia.Controls;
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
        var dialog = PanelWindow("DJ style editor", 670);
        using var session = new DraftLoop(_document);
        using var pending = new CancellationTokenSource();
        var token = pending.Token;
        var compare = new PreviewSwitch(session);
        var settings = _document.Options with { DjMix = true, MedianTempo = false };
        var current = pair.To.FadeIn?.Dj;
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
        var bass = new CheckBox { Content = "Swap bass", IsChecked = settings.SwapBass, Name = "DjSwap" };
        var protect = new CheckBox { Content = "Lock this pair", Name = "DjProtect" };
        var regenerate = new Button { Content = "Regenerate" };
        var retry = new Button { Content = "Retry audio" };
        var project = new Button { Content = "Set project mode" };
        var use = new Button { Content = "Apply", Classes = { "accent" }, IsEnabled = false };
        var first = new Button { Content = "A · Current" };
        var second = new Button { Content = "B · Draft" };
        var stop = new Button { Content = "Stop" };
        TextBlock Text(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) };
        var reason = Text("DjReason");
        var details = Text("DjDetails");
        var note = Text("DjStatus");
        var graph = new DjStyleGraph { Name = "DjGraph", Height = 96 };
        ToolTip.SetTip(graph, "Top: outgoing bass in blue, incoming bass in green. Each voice shows the source phrase in blue and repetitions in violet.");
        session.Status = text => note.Text = text;
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var control in controls) row.Children.Add(control);
            return row;
        }
        var grid = new StackPanel { Spacing = 8, Margin = new Thickness(14) };
        grid.Children.Add(header);
        grid.Children.Add(Row(new TextBlock { Text = "Project", VerticalAlignment = VerticalAlignment.Center }, mode, project, protect));
        grid.Children.Add(Row(style, bass, regenerate, retry));
        grid.Children.Add(reason);
        grid.Children.Add(graph);
        grid.Children.Add(details);
        grid.Children.Add(Row(first, second, stop, compare.Controls));
        grid.Children.Add(note);
        grid.Children.Add(DialogButtons(dialog, "Cancel", use));
        dialog.Content = new ScrollViewer { Content = grid };
        ToolTip.SetTip(regenerate, "Compare just these two tunes again, including their rendered audio. Select Automatic for all eligible styles.");
        ToolTip.SetTip(project, "Save this DJ Mix mode for future planning. Leave the current timeline unchanged.");
        ToolTip.SetTip(use, "Apply the proposed handover and the selected project mode together in one undo step.");
        ToolTip.SetTip(mode, "Classic favours smooth phrases. Club varies rhythm and bass. Creative favours gated fills and pitched layers.");
        Mix? draft = null;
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
            finally { if (active == attempt) active = null; }
        }

        async Task Update(CancellationToken cancel)
        {
            draft = null;
            second.IsEnabled = use.IsEnabled = false;
            if (!Valid()) { note.Text = "The project changed. Reopen this editor."; return; }
            var options = Options();
            string? forced = style.SelectedIndex > 0 ? style.SelectedItem as string : null;
            var blend = options.Blend with
            {
                Style = forced, Tempo = pair.To.Speed == 1 ? MixTempo.Own : MixTempo.Kept, SwapBass = bass.IsChecked == true,
                Bars = Math.Max(4, pair.To.FadeIn?.Automatic?.Bars ?? options.Bars), Preview = audio, Cancel = cancel
            };
            var mix = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain, Options = options };
            var a = mix.Clips[left];
            var b = mix.Clips[right];
            if (blend.Preview != null) note.Text = "Scoring this handover…";
            var changed = blend.Preview == null
                ? Blend.Edit(mix, a, b, null, blend)
                : await Task.Run(() => Blend.Edit(mix, a, b, null, blend), cancel);
            if (cancel.IsCancellationRequested || !Valid()) return;
            var choice = b.FadeIn?.Dj;
            bool available = changed != null && choice != null && (forced == null || choice.Style == forced);
            graph.Show(available ? a : pair.From, available ? b : pair.To);
            if (!available)
            {
                if (session.Active && compare.HearingB) session.Stop();
                reason.Text = DjMix.Purpose(forced ?? current?.Style ?? "");
                details.Text = forced == "Bass Exchange" && !blend.SwapBass ? "Turn on Swap bass to choose Bass Exchange." :
                    "Needs compatible measured phrases, a steady grid, room for four bars and free voice loops. Manual curves and protected notes stay intact.";
                note.Text = pair.From.Analysis == null || pair.To.Analysis == null
                    ? "Missing analysis. Check the SID files and use Retry audio." : "Showing current transition.";
                return;
            }
            draft = mix;
            use.IsEnabled = second.IsEnabled = true;
            string basis = forced != null ? "Manual" : $"{options.Mode} · {choice!.PreviousStyle ?? "first pair"} →";
            reason.Text = $"{basis}  {choice!.Style}   ·   {DjMix.Purpose(choice.Style)}";
            string proof = choice.MissingAudio ? "Audio unavailable · rhythm and pitch only" :
                choice.Previews > 0 ? $"{choice.Previews} stereo previews" : "Pattern ranking · Regenerate for audio scoring";
            string loops = string.Join(" + ", DjMix.LoopVoices(a).Select(v => $"V{v}"));
            details.Text = $"{b.FadeIn?.Automatic?.Bars} bars   ·   Tempo {choice.Tempo}   ·   {loops}   ·   {proof}";
            note.Text = "A/B plays the overlap with two seconds of context on each side.";
            if (session.Active && compare.HearingB) Listen(true);
        }

        void Listen(bool edited)
        {
            var span = ReviewRange(pair, 2, 2);
            PreviewSwitch.Region? proposed = null;
            if (draft != null)
            {
                var range = ReviewRange(pair with { From = draft.Clips[left], To = draft.Clips[right] }, 2, 2);
                proposed = new(draft, range.From, range.To, draft.Clips[right]);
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
        second.Click += (_, _) => Listen(true);
        stop.Click += (_, _) => session.Stop();
        use.Click += (_, _) =>
        {
            if (draft is not { } take || !Valid()) return;
            session.Stop();
            if (protect.IsChecked == true) take.Clips[right].LockTransition = true;
            _document.Edit(() =>
            {
                source.Options = take.Options;
                var previous = source.Clips;
                source.Clips = take.Clips;
                source.FollowMarkers(previous);
            }, "DJ style");
            _document.Select(source.Clips[right]);
            Timeline.Reveal(source.Clips[right]);
            dialog.Close();
        };
        dialog.Closed += (_, _) => pending.Cancel();
        Refresh();
        await dialog.ShowDialog(this);
        Prioritize();
    }
}
