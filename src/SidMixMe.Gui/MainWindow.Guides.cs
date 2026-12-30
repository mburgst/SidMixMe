using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void JumpHotCue(Clip clip, int slot)
    {
        if (clip.HotCues?.FirstOrDefault(c => c.Slot == slot) is not { } cue)
        {
            Say($"Cue {(char)('A' + slot)} is empty. Choose Beat grid → Hot cues & anchors.");
            return;
        }
        double at = clip.ArrangedCue(cue);
        if (at < clip.In || at >= clip.Out)
        {
            Say($"{cue.Name} is outside this clip. Open Beat grid to hear it.");
            return;
        }
        Seek(MixDocument.PlaceOf(clip, at));
        Say($"{(char)('A' + slot)}  ·  {cue.Name}");
    }

    private async Task<double> EditGuides(Window parent, Clip draft, double cursor)
    {
        // Work on a private source. Neither the nested editor nor its audition
        // changes the project or settings until Beat grid is applied.
        var dialog = PanelWindow("Hot cues & anchors", 666);
        var source = draft.Copy();
        var mix = new Mix { Clips = [source] };
        using var session = new DraftLoop(_document);
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = text => status.Text = text;
        var time = new TextBox { Name = "GuideTime", Width = 104 };
        var name = new TextBox { Name = "HotName", Width = 176, MaxLength = HotCue.MaxName, PlaceholderText = "Cue name" };
        var colour = new ComboBox { Name = "HotColour", ItemsSource = Colours.Tunes.Select(c => c.Name).ToArray(), Width = 109 };
        string[] roles = ["Auto", "Mix In", "Mix Out", "Drop", "Break", "Loop", "Jump"];
        var role = new ComboBox { Name = "HotRole", ItemsSource = roles, Width = 110 };
        ToolTip.SetTip(role, "Mix In and Mix Out take priority. Auto uses the tune half. Drop, Break, Loop and Jump are personal landmarks.");
        var pulse = new TextBox { Name = "AnchorTempo", Width = 90 };
        var anchors = new ComboBox { Name = "AnchorList", Width = 330, PlaceholderText = "No anchors" };
        var phrases = new ComboBox { Name = "PhraseList", Width = 450, PlaceholderText = "No complete phrases" };
        var audition = new Button { Content = "Hear" };
        var snap = new Button { Content = "Snap" };
        var setCue = new Button { Content = "Set cue" };
        var clear = new Button { Content = "Clear" };
        var add = new Button { Content = "Set downbeat" };
        var remove = new Button { Content = "Remove" };
        var use = new Button { Content = "Use edits", Classes = { "accent" } };
        var keys = new Button[HotCue.Slots];
        int slot = 0;
        BeatPhrase[] choices = [];
        bool filling = false;
        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var control in controls) row.Children.Add(control);
            return row;
        }
        static bool Number(TextBox field, out double value) => double.TryParse(field.Text?.Replace(',', '.'),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        void Goto(double position)
        {
            if (session.Active) { session.Stop(); audition.Content = "Hear"; }
            time.Text = position.ToString("0.######");
            pulse.Text = Beats.Grid(source, position).Bpm?.ToString("0.#####") ?? "";
        }
        bool Read(out double position)
        {
            if (Number(time, out position) && position >= 0 && position < source.Length) return true;
            status.Text = $"Enter source seconds from 0 to less than {source.Length:0.###}.";
            return false;
        }
        void Select(int selected)
        {
            slot = selected;
            foreach (var (index, button) in keys.Index())
            {
                var cue = source.HotCues?.FirstOrDefault(c => c.Slot == index);
                string letter = ((char)('A' + index)).ToString();
                button.Content = $"{letter}{(cue is null ? "" : " ●")}";
                button.Foreground = cue is null ? Brush.Parse(Colours.Soft) : Colours.Tunes[cue.Colour].Title;
                button.BorderBrush = index == selected ? Brush.Parse(Colours.Accent) : Brushes.Transparent;
                button.BorderThickness = new Thickness(2);
                ToolTip.SetTip(button, cue is null ? $"Set cue {letter}" : $"{cue.Name}   ·   {roles[(int)cue.Kind]}   ·   {cue.At:0.###} s   ·   Ctrl+Alt+{index + 1}");
                if (index != selected) continue;
                name.Text = cue?.Name ?? "";
                colour.SelectedIndex = cue?.Colour ?? index;
                role.SelectedIndex = (int)(cue?.Kind ?? HotCueKind.Auto);
                clear.IsEnabled = cue is not null;
                if (cue is not null) Goto(cue.At);
            }
        }
        void Refresh()
        {
            filling = true;
            anchors.ItemsSource = (source.GridAnchors ?? []).Select(a => $"{a.At:0.###} s  ·  {a.Bpm:0.###} BPM").ToArray();
            anchors.PlaceholderText = anchors.ItemCount > 0 ? "Choose an anchor" : "No anchors";
            remove.IsEnabled = false;
            choices = [.. BeatPhrase.In(source)];
            phrases.PlaceholderText = choices.Length > 0 ? "Choose a phrase" : "No complete phrases";
            phrases.ItemsSource = choices.Select(p => $"{TimelineView.Clock(p.At, true)}   ·   {p.Bars} bars   ·   {p.Confidence:P0} grid confidence").ToArray();
            filling = false;
        }
        for (int i = 0; i < keys.Length; i++)
        {
            int index = i;
            keys[i] = new Button { Width = 58, Name = $"Hot{i}", HorizontalContentAlignment = HorizontalAlignment.Center };
            keys[i].Click += (_, _) => Select(index);
        }
        setCue.Click += (_, _) =>
        {
            if (!Read(out double at)) return;
            string title = name.Text?.Trim() ?? "";
            if (title.Length == 0) title = $"Cue {(char)('A' + slot)}";
            HotCue cue = new(slot, at, title, colour.SelectedIndex, (HotCueKind)role.SelectedIndex);
            if (!HotCue.Valid([cue])) { status.Text = "Choose a colour and a short cue name."; return; }
            source.HotCues = [.. (source.HotCues ?? []).Where(c => c.Slot != slot).Append(cue).OrderBy(c => c.Slot)];
            Select(slot);
            status.Text = $"{title} set to {at:0.###} s.";
        };
        clear.Click += (_, _) =>
        {
            source.HotCues = source.HotCues?.Where(c => c.Slot != slot).ToArray();
            if (source.HotCues is { Length: 0 }) source.HotCues = null;
            Select(slot);
            status.Text = "Cue cleared.";
        };
        snap.Click += (_, _) =>
        {
            if (Read(out double at)) Goto(Math.Min(Math.Max(0, source.Length - 0.001), Beats.Snap(source, at)));
        };
        audition.Click += (_, _) =>
        {
            if (session.Active) { session.Stop(); audition.Content = "Hear"; return; }
            if (!Read(out double at)) return;
            double end = Math.Min(source.Length, at + 8);
            session.Start(mix, at, end, new Audio.BeatClick(source, at, end));
            if (session.Active) audition.Content = "Stop";
        };
        anchors.SelectionChanged += (_, _) =>
        {
            if (filling) return;
            remove.IsEnabled = anchors.SelectedIndex >= 0;
            if (source.GridAnchors is { } list && (uint)anchors.SelectedIndex < list.Length) Goto(list[anchors.SelectedIndex].At);
        };
        phrases.SelectionChanged += (_, _) =>
        {
            if (!filling && (uint)phrases.SelectedIndex < choices.Length) Goto(choices[phrases.SelectedIndex].At);
        };
        add.Click += (_, _) =>
        {
            if (!Read(out double at)) return;
            if (!Number(pulse, out double bpm) || bpm is < Beats.MinBpm or > Beats.MaxBpm)
            {
                status.Text = "Enter a tempo from 20 to 600 BPM.";
                return;
            }
            BeatAnchor[] updated = [.. (source.GridAnchors ?? []).Where(a => Math.Abs(a.At - at) > 0.0005).Append(new(at, bpm)).OrderBy(a => a.At)];
            if (!BeatAnchor.Valid(updated)) { status.Text = $"Up to {BeatAnchor.MaxCount} anchors per tune."; return; }
            source.GridAnchors = updated;
            Refresh();
            anchors.SelectedIndex = Array.FindIndex(updated, a => a.At == at);
            status.Text = $"New bar at {at:0.###} s. Press Hear to check the metronome.";
        };
        remove.Click += (_, _) =>
        {
            if (anchors.SelectedIndex < 0 || source.GridAnchors is not { } list) return;
            source.GridAnchors = list.Length == 1 ? null : [.. list.Where((_, i) => i != anchors.SelectedIndex)];
            if (session.Active) { session.Stop(); audition.Content = "Hear"; }
            Refresh();
            status.Text = "Anchor removed.";
        };
        double result = cursor;
        use.Click += (_, _) =>
        {
            if (!(draft.GridAnchors ?? []).SequenceEqual(source.GridAnchors ?? [])) draft.GridAnchors = source.GridAnchors;
            draft.HotCues = source.HotCues;
            if (Number(time, out double at) && at >= 0 && at < source.Length) result = at;
            dialog.Close();
        };
        Goto(cursor);
        Select(0);
        Refresh();
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 9,
                Children =
                {
                    Row(Label("Source seconds"), time, snap, audition),
                    Row(Label("Phrases"), phrases),
                    Label("Hot cues    ·    Ctrl+Alt+1–8 on the timeline"),
                    Row(keys),
                    Row(name, colour, role, setCue, clear),
                    Label("Beat anchors    ·    Start a new bar and tempo at the source time above."),
                    Row(Label("BPM"), pulse, add),
                    Row(anchors, remove),
                    new TextBlock { Text = "Apply in Beat grid to save. Edited cues become defaults for this SID and song.", TextWrapping = TextWrapping.Wrap },
                    status, DialogButtons(dialog, "Cancel", use)
                }
            }
        };
        await dialog.ShowDialog(parent);
        return result;
    }
}
