using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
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
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38, Name = "ChoiceReason" };
        var current = choices.FirstOrDefault(c => c.Settings == null);
        var recommended = choices.MaxBy(c => c.Rating.Score);
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brush.Parse(Colours.Soft) };
        var bridge = new Button { Content = "Find bridge…" };
        var listen = new Button { Content = "Loop", Name = "ChoiceListen" };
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
        void Show(bool play)
        {
            session.Stop();
            listen.Content = "Loop";
            apply.IsEnabled = listen.IsEnabled = false;
            if (list.SelectedItem is not TransitionChoice choice) return;
            int change = choice.Rating.Score - (current?.Rating.Score ?? 0);
            string label = choice == recommended ? "Best score" : choice.Name;
            string difference = choice == current ? "" : $"  ({change:+0;-0;0} vs current)";
            detail.Text = $"{label}{difference}   ·   {choice.Rating.Reason}";
            detail.Foreground = Brush.Parse(choice.Pair.HasIssue ? Colours.Warning : Colours.Text);
            apply.IsEnabled = choice.Settings != null;
            var (from, to) = ReviewRange(choice.Pair, 4, 4);
            listen.IsEnabled = to - from >= 0.05;
            status.Text = $"{TimelineView.Clock(from, true)} – {TimelineView.Clock(to, true)}   ·   Select a row while looping to compare.";
            if (!play || !listen.IsEnabled) return;
            session.Start(choice.Draft, from, to);
            if (session.Active) listen.Content = "Stop";
        }
        list.SelectionChanged += (_, _) => Show(session.Active);
        list.DoubleTapped += (_, e) => { if (e.Source is Control { DataContext: TransitionChoice }) Show(true); };
        listen.Click += (_, _) => Show(!session.Active);
        bool Unchanged()
        {
            if (_document.Snapshot == snapshot && Blend.CanEdit(_document.Mix, pair.From, pair.To)) return true;
            status.Text = "Project changed. Reopen this transition to compare it again.";
            return false;
        }
        apply.Click += (_, _) =>
        {
            if (list.SelectedItem is not TransitionChoice { Settings: { } settings } choice || !Unchanged()) return;
            session.Stop();
            string? message = null;
            _document.Edit(() => message = Blend.Edit(_document.Mix, pair.From, pair.To, settings, options.Blend),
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
                new TextBlock { Text = "Compare estimates for the actual overlap. Apply changes only this transition.",
                    TextWrapping = TextWrapping.Wrap },
                list, detail, status,
                new TextBlock { Text = why, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Soft) },
                DialogButtons(dialog, "Cancel", bridge, listen, apply)
            }
        } };
        list.SelectedItem = recommended;
        try { await dialog.ShowDialog(owner); }
        finally { session.Stop(); Prioritize(); }
        if (find && neighbour != null)
        {
            if (owner != this) owner.Close();
            FindBridge(neighbour);
        }
    }
}
