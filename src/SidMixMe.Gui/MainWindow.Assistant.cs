using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void AssistTransition()
    {
        var mix = _document.Mix;
        var pairs = Blend.Transitions(mix);
        var selected = _document.Selected;
        var pair = pairs.FirstOrDefault(p => p.To == selected) ?? pairs.FirstOrDefault(p => p.From == selected)
            ?? pairs.MinBy(p => Math.Abs(p.To.Start - _cursor));
        if (pair == null) return;
        if (!Blend.CanEdit(mix, pair.From, pair.To)) { Say("Unlock the tunes and transition first."); return; }
        _ = CompareTransitions(pair, this);
    }

    private async Task CompareTransitions(TransitionInfo pair, Window owner)
    {
        if (!Blend.CanEdit(_document.Mix, pair.From, pair.To)) return;
        var snapshot = _document.Snapshot;
        var options = _document.Options;
        var choices = TransitionChoice.Compare(_document.Mix, pair, options);
        var dialog = PanelWindow("Transition assistant", 628);
        using var session = new DraftLoop(_document);
        var list = new ListBox
        {
            Name = "TransitionChoices", ItemsSource = choices,
            Height = Math.Min(158, ClientSize.Height - 325)
        };
        // Keep the controls stationary while A and B have different explanations.
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            Height = 72, Name = "ChoiceReason" };
        var music = new TextBlock { Name = "ChoiceMusic", TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Accent) };
        var conflicts = new TextBlock { Name = "ChoiceConflicts", TextTrimming = TextTrimming.CharacterEllipsis };
        var protect = new CheckBox { Content = "Lock after applying", Name = "ProtectChoice" };
        ToolTip.SetTip(protect, "Preserve the chosen handover when updating the mix. Unlock it in Transitions.");
        var current = choices.FirstOrDefault(c => c.Settings == null);
        var recommended = choices.MaxBy(c => c.Rating.Score);
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush.Parse(Colours.Soft) };
        var bridge = new Button { Content = "Find bridge…" };
        var listen = new Button { Content = "Loop", Name = "ChoiceListen" };
        var balance = new CheckBox { Content = "Match level", Name = "ChoiceLevel" };
        var original = new Button { Content = "A · Current", IsEnabled = current != null };
        var alternative = new Button { Content = "B · Alternative" };
        var alternate = new CheckBox { Content = "Auto", Name = "ChoiceAuto" };
        var interval = TransitionWindow.Interval("ChoiceInterval");
        ToolTip.SetTip(alternate, "Automatically alternate between the current fade and the selected alternative on a downbeat.");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        var comparison = choices.FirstOrDefault(c => c.Settings is not null);
        alternative.IsEnabled = comparison != null;
        var apply = new Button { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        var linked = _links.Entries;
        int incoming = _document.Mix.Setlist.FindIndex(c => linked.GetValueOrDefault(c.Id)?.First == pair.To);
        var neighbour = incoming > 0 && linked.GetValueOrDefault(_document.Mix.Setlist[incoming - 1].Id)?.First == pair.From
            ? _document.Mix.Setlist[incoming] : null;
        bridge.IsEnabled = neighbour is not null && pair.To.Transition is null;
        string why = neighbour is null ? "Find a bridge requires adjacent entries in the same setlist order."
            : pair.To.Transition is not null ? "Restore project defaults in Edit before inserting a bridge."
            : "Find a bridge compares both handovers before inserting a tune in the setlist.";
        ToolTip.SetTip(bridge, why);
        session.Status = text =>
        {
            status.Text = text;
            if (!session.Active) listen.Content = "Loop";
        };
        bool following = false;
        void Show(bool play)
        {
            if (!play) session.Stop();
            listen.Content = "Loop";
            apply.IsEnabled = listen.IsEnabled = false;
            if (list.SelectedItem is not TransitionChoice choice) return;
            if (choice.Settings is not null) comparison = choice;
            alternate.IsEnabled = comparison is not null && current is not null &&
                ComparePoint.For(current.Pair.To).BeatFrames > 0 && ComparePoint.For(comparison.Pair.To).BeatFrames > 0;
            int change = choice.Rating.Score - (current?.Rating.Score ?? 0);
            string label = choice == recommended ? "Best score" : choice.Name;
            string difference = choice == current ? "" : $"  ({change:+0;-0;0} vs current)";
            detail.Text = $"{label}{difference}   ·   {choice.Intent} {choice.Rating.Reason}";
            ToolTip.SetTip(detail, detail.Text);
            music.Text = choice.Music;
            conflicts.Text = choice.Conflicts;
            ToolTip.SetTip(conflicts, conflicts.Text);
            detail.Foreground = Brush.Parse(choice.Pair.HasIssue ? Colours.Warning : Colours.Text);
            apply.IsEnabled = choice.Settings != null;
            var (from, to) = ReviewRange(choice.Pair, 4, 4);
            listen.IsEnabled = to - from >= 0.05;
            status.Text = $"{TimelineView.Clock(from, true)} – {TimelineView.Clock(to, true)}   ·   Select a row while looping to compare.";
            if (!play || !listen.IsEnabled) { session.Stop(); return; }
            if (!following)
            {
                DraftLoop.Partner? partner = null;
                if (alternate.IsEnabled && alternate.IsChecked == true &&
                    (choice == current ? comparison : current) is { } other)
                {
                    var (start, end) = ReviewRange(other.Pair, 4, 4);
                    partner = new(other.Draft, start, end, other.Pair.To, 2 << interval.SelectedIndex);
                }
                session.Compare(choice.Draft, from, to, choice.Pair.To, balance.IsChecked == true, partner);
            }
            if (session.Active) listen.Content = "Stop";
        }
        void Audition(TransitionChoice? choice)
        {
            if (choice == null) return;
            bool switched = !ReferenceEquals(list.SelectedItem, choice);
            list.SelectedItem = choice;
            list.ScrollIntoView(choice);
            if (!switched || !session.Active) Show(true);
        }
        original.Click += (_, _) => Audition(current);
        alternative.Click += (_, _) => Audition(comparison);
        list.SelectionChanged += (_, _) => Show(session.Active);
        balance.IsCheckedChanged += (_, _) => Show(session.Active);
        alternate.IsCheckedChanged += (_, _) => Show(session.Active);
        interval.SelectionChanged += (_, _) => { if (interval.SelectedIndex >= 0) Show(session.Active); };
        dialog.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.A or Key.B)) return;
            if ((e.Key == Key.A ? current : comparison) is { } choice)
            {
                list.SelectedItem = choice;
                e.Handled = true;
            }
        };
        timer.Tick += (_, _) =>
        {
            if (alternate.IsChecked == true && session.HeardMix is { } mix &&
                choices.FirstOrDefault(c => c.Draft == mix) is { } heard && !ReferenceEquals(list.SelectedItem, heard))
            {
                following = true;
                try { list.SelectedItem = heard; list.ScrollIntoView(heard); }
                finally { following = false; }
            }
        };
        list.DoubleTapped += (_, e) => { if (e.Source is Control { DataContext: TransitionChoice }) Show(true); };
        listen.Click += (_, _) => Show(!session.Active);
        bool Unchanged()
        {
            if (_document.Snapshot == snapshot && Blend.CanEdit(_document.Mix, pair.From, pair.To)
                && ReferenceEquals(pair.From.Analysis, current?.Pair.From.Analysis)
                && ReferenceEquals(pair.To.Analysis, current?.Pair.To.Analysis)) return true;
            status.Text = "Project or tune analysis changed. Reopen this transition.";
            return false;
        }
        apply.Click += (_, _) =>
        {
            if (list.SelectedItem is not TransitionChoice { Settings: not null } choice || !Unchanged()) return;
            session.Stop();
            string? message = null;
            _document.Edit(() => message = choice.Apply(_document.Mix, pair, options, protect.IsChecked == true),
                $"{choice.Name} into {pair.To.Title}");
            if (message is null) { status.Text = "No room for this fade. Try a shorter one."; return; }
            _document.Select(pair.To);
            Timeline.Reveal(pair.To);
            Say(message);
            dialog.Close();
        };
        bool find = false;
        bridge.Click += (_, _) =>
        {
            if (!Unchanged()) return;
            find = true;
            dialog.Close();
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 9, Children =
            {
                new TextBlock { Text = $"{pair.From.Title}  →  {pair.To.Title}", TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = FontWeight.SemiBold },
                list, music, detail,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { protect, conflicts } },
                status,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { original, alternative, balance, alternate, interval } },
                DialogButtons(dialog, "Cancel", bridge, listen, apply)
            }
        } };
        list.SelectedItem = recommended;
        timer.Start();
        try { await dialog.ShowDialog(owner); }
        finally { timer.Stop(); session.Stop(); Prioritize(); }
        if (find && neighbour != null)
        {
            if (owner != this) owner.Close();
            FindBridge(neighbour);
        }
    }
}
