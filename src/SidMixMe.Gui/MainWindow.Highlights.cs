using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal async void ShowHighlights(Clip tune)
    {
        var dialog = PanelWindow("Must Play", 540);
        using var session = new DraftLoop(_document);
        var parts = tune.MustPlay ?? [];
        var list = new ListBox { Height = 145, Name = "Highlights" };
        var from = new TextBox { Name = "HighlightFrom", Width = 104, Text = "0:00" };
        var to = new TextBox { Name = "HighlightTo", Width = 104, Text = RangeTime(Math.Min(tune.Length, 15)) };
        var add = new Button { Content = "Add range" };
        var use = new Button { Content = "Timeline range" };
        var remove = new Button { Content = "Remove" };
        var hear = new Button { Content = "Hear" };
        var stop = new Button { Content = "Stop" };
        var apply = new Button { Content = "Apply", Classes = { "accent" } };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Warning) };
        session.Status = s => status.Text = s;
        bool Read(out MixRange range)
        {
            range = new(0, 0);
            if (ReadTime(from, out double a) && ReadTime(to, out double b) && b > a && b <= tune.Length + 0.0005)
            {
                range = new(a, Math.Min(b, tune.Length));
                if (range.IsValid) return true;
            }
            status.Text = $"Enter a start and a later end up to {RangeTime(tune.Length)}.";
            return false;
        }
        void Fill(double a, double b) => (from.Text, to.Text) = (RangeTime(a), RangeTime(b));
        void Refresh(int i)
        {
            list.ItemsSource = parts.Select(p => $"{RangeTime(p.From)}    –    {RangeTime(p.To)}").ToArray();
            list.SelectedIndex = Math.Min(i, parts.Length - 1);
            remove.IsEnabled = list.SelectedIndex >= 0;
            status.Text = $"{parts.Length} saved on Apply. Overlapping ranges merge.";
        }
        list.SelectionChanged += (_, _) =>
        {
            remove.IsEnabled = list.SelectedIndex >= 0;
            if (list.SelectedIndex is int i && i >= 0 && i < parts.Length) Fill(parts[i].From, parts[i].To);
        };
        use.IsEnabled = _document.Mix.Range != null;
        use.Click += (_, _) =>
        {
            if (_document.Mix.Range is not { } range) return;
            foreach (var clip in _document.Mix.Decks.Where(c => c.SourceId == tune.Id && c.Song == tune.Song))
                if (MixDocument.PositionIn(clip, range.From) is double a && MixDocument.PositionIn(clip, range.To) is double b &&
                    clip.ToTune(a) < clip.ToTune(b) && Math.Abs(clip.ToTune(b) - clip.ToTune(a) - (b - a)) < 1e-5)
                {
                    Fill(clip.ToTune(a), clip.ToTune(b));
                    status.Text = "Source times loaded. Click Add range to keep them.";
                    return;
                }
            status.Text = "Select a range inside one pass of this tune on the timeline.";
        };
        add.Click += (_, _) =>
        {
            if (!Read(out var part)) return;
            parts = Mixing.Clip.MergeHighlights(parts.Append(part));
            Refresh(Array.FindIndex(parts, p => p.From <= part.From && p.To >= part.To));
        };
        remove.Click += (_, _) =>
        {
            int i = list.SelectedIndex;
            parts = [.. parts.Where((_, j) => i != j)];
            Refresh(i);
        };
        hear.Click += (_, _) =>
        {
            if (!Read(out var part)) return;
            var original = tune.Copy();
            (original.Start, original.In, original.Out, original.Loop, original.Speed, original.Tempo) = (0, 0, tune.Length, null, 1, new Curve());
            session.Start(new Mix { Clips = [original] }, part.From, part.To);
        };
        stop.Click += (_, _) => session.Stop();
        apply.Click += (_, _) =>
        {
            if (_document.Mix.Setlist.Contains(tune) && !(tune.MustPlay ?? []).SequenceEqual(parts))
                _document.Edit(() => tune.MustPlay = parts.Length == 0 ? null : parts, "Must Play");
            dialog.Close();
        };
        Refresh(0);
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 9, Children =
            {
                new TextBlock { Text = $"{tune.Title}   ·   {RangeTime(tune.Length)}", TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Enter original tune times (m:ss). Add each range to keep it clear of automatic cuts and crossfades, even if the mix runs longer.", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                    { new TextBlock { Text = "From", VerticalAlignment = VerticalAlignment.Center }, from,
                      new TextBlock { Text = "To", VerticalAlignment = VerticalAlignment.Center }, to, add } },
                list,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { use, hear, stop, remove } },
                status, DialogButtons(dialog, "Cancel", apply)
            }
        } };
        await dialog.ShowDialog(this);
    }
}
