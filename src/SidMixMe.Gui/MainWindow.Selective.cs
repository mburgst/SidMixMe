using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private static string TransitionValues(TransitionInfo edge)
    {
        static string Bpm(Clip c, double at) =>
            c.Bpm is { } bpm ? $"{bpm * c.Speed * c.Tempo.At(at):0.#}" : "—";
        static string Level(Clip c)
        {
            double gain = c.Gain * c.LevelFactor;
            return gain > 0 ? $"{20 * Math.Log10(gain):+0.0;-0.0;0.0}" : "−∞";
        }
        var (a, b) = (edge.From, edge.To);
        double fade = a.FadeOut is { } f ? MixDocument.PlaceOf(a, f.To) - MixDocument.PlaceOf(a, f.From) : 0;
        return $"{Bpm(a, a.FadeOut?.From ?? a.Out)} → {Bpm(b, b.FadeIn?.To ?? b.In)} BPM    ·    {fade:0.00} s fade    ·    {Level(a)} → {Level(b)} dB";
    }

    private async Task<bool> ChooseTransitions(Window owner, MixProposal proposal, bool warningsOnly)
    {
        var dialog = PanelWindow("Choose transitions", 644);
        using var session = new DraftLoop(_document);
        var plan = await Task.Run(() => new SelectiveMix(proposal.Before, proposal.After.Options!));
        if (!owner.IsVisible) return false;
        var choices = plan.Choices;
        if (choices.Length == 0) return false;
        HashSet<int> selected = [], protect = [];
        SelectedMix? result = null;
        TransitionInfo[] edges = [];
        var list = new ComboBox { Name = "PairList", HorizontalAlignment = HorizontalAlignment.Stretch };
        var replace = new CheckBox { Content = "Optimize this pair", Name = "SelectPair" };
        var keep = new CheckBox { Content = "Protect after applying", Name = "ProtectPair" };
        var problems = new Button { Content = "Warnings only" };
        var all = new Button { Content = "All editable" };
        var none = new Button { Content = "None" };
        var current = new Button { Content = "A · Current" };
        var after = new Button { Content = "B · Selection" };
        var stop = new Button { Content = "Stop" };
        var apply = new Button { Content = owner == this ? "Apply selection" : "Use in draft", Classes = { "accent" } };
        var before = new TextBlock();
        var proposed = new TextBlock { Foreground = Brush.Parse(Colours.Accent) };
        var reason = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Warning) };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var total = new TextBlock { TextWrapping = TextWrapping.Wrap };
        session.Status = t => status.Text = t;
        bool updating = false;
        int index = 0;
        void Details()
        {
            updating = true;
            var pair = choices[index];
            replace.IsChecked = selected.Contains(index);
            replace.IsEnabled = pair.Block == null;
            keep.IsChecked = protect.Contains(index) || pair.Original.To.LockTransition;
            keep.IsEnabled = !pair.Original.To.LockTransition;
            before.Text = $"Current     {TransitionValues(pair.Original)}";
            proposed.Text = result == null ? "" : $"Selected   {TransitionValues(edges[index])}";
            reason.Text = result?.Skipped.GetValueOrDefault(index) ?? pair.Block ??
                pair.Original.Reason ?? (pair.Warning ? "Difficult match" : "No warning on this transition.");
            updating = false;
        }
        CancellationTokenSource? active = null;
        dialog.Closed += (_, _) => active?.Cancel();
        async void Rebuild()
        {
            session.Stop();
            active?.Cancel();
            using var work = active = new CancellationTokenSource();
            var token = work.Token;
            var picks = new HashSet<int>(selected);
            var locks = new HashSet<int>(protect);
            result = null;
            after.IsEnabled = apply.IsEnabled = false;
            Details();
            total.Text = "Updating transitions…";
            try
            {
                var computed = await Task.Run(() =>
                {
                    var draft = plan.Preview(picks, locks, token);
                    token.ThrowIfCancellationRequested();
                    var pairs = Blend.Transitions(draft.Draft).ToArray();
                    return (draft, pairs, duration: AutoMix.Duration(draft.Draft.Clips));
                }, token);
                if (token.IsCancellationRequested) return;
                (result, edges) = (computed.draft, computed.pairs);
                double duration = computed.duration;
                total.Text = $"{result.Applied.Count} optimized   ·   {protect.Count} new {(protect.Count == 1 ? "lock" : "locks")}   ·   {result.Skipped.Count} skipped   ·   {TimelineView.Clock(duration, true)}{TargetDifference(duration, proposal.After.Options!)}";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                if (token.IsCancellationRequested) return;
                total.Text = e.Message;
            }
            finally { if (active == work) active = null; }
            after.IsEnabled = result != null;
            apply.IsEnabled = result != null && (result.Applied.Count > 0 || protect.Count > 0);
            updating = true;
            list.ItemsSource = choices.Select((p, i) =>
                $"{i + 1}.  {(result?.Applied.Contains(i) == true ? "✓ " : "")}{(protect.Contains(i) || p.Original.To.LockTransition ? "🔒 " : "")}{(p.Warning ? "!  " : "")}{p.Original.From.Title}   →   {p.Original.To.Title}").ToArray();
            list.SelectedIndex = index;
            Details();
        }
        void Select(bool warnings)
        {
            selected = [.. Enumerable.Range(0, choices.Length).Where(i => choices[i].Block == null && (!warnings || choices[i].Warning))];
            index = selected.DefaultIfEmpty(index).Min();
            Rebuild();
        }
        void Toggle(CheckBox check, HashSet<int> set)
        {
            if (updating) return;
            if (check.IsChecked == true) set.Add(index); else set.Remove(index);
            Rebuild();
        }
        var compare = new PreviewSwitch(session);
        PreviewSwitch.Region Region(Mix mix, Clip entry)
        {
            var (from, to) = PreviewRange(entry);
            return new(mix, from, to, entry);
        }
        void Hear(bool useB) => compare.Play(useB, Region(proposal.Before, choices[index].Original.To),
            result == null ? null : Region(result.Draft, edges[index].To));
        list.SelectionChanged += (_, _) =>
        {
            if (updating || list.SelectedIndex < 0) return;
            session.Stop();
            index = list.SelectedIndex;
            Details();
        };
        replace.IsCheckedChanged += (_, _) => Toggle(replace, selected);
        keep.IsCheckedChanged += (_, _) => Toggle(keep, protect);
        all.Click += (_, _) => Select(false);
        problems.Click += (_, _) => Select(true);
        none.Click += (_, _) => { selected.Clear(); protect.Clear(); Rebuild(); };
        current.Click += (_, _) => Hear(false);
        after.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => session.Stop();
        apply.Click += (_, _) => { proposal.Accepted = result?.Detach(); dialog.Close(true); };
        Select(warningsOnly);
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 9, Children =
            {
                new TextBlock { Text = owner != this ? "Choose fades for the draft. Existing edits and locked handovers stay in place." : "Current timeline order and base speeds stay in place. Choose fades below. Use a full update to apply other setlist changes.", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { problems, all, none } },
                list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 15, Children = { replace, keep } },
                before, proposed, reason,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { current, after, stop, compare.Controls } },
                status, total, DialogButtons(dialog, "Cancel", apply)
            }
        } };
        return await dialog.ShowDialog<bool>(owner);
    }
}
