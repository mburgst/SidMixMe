using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private bool _restoringRows;
    private string _listDuration = "";

    private string[] MarkedIds() => SetlistBox.SelectedItems?.OfType<SetlistRow>().Select(r => r.Id).ToArray() ?? [];

    // Selection order and setlist order can differ. Always preserve the latter.
    private List<Clip> SelectedTunes()
    {
        var ids = MarkedIds().ToHashSet();
        return _document.Mix.Setlist.FindAll(c => ids.Contains(c.Id));
    }

    private void MarkBlock(IEnumerable<string> ids, bool focus = false)
    {
        var wanted = ids.ToHashSet();
        if (SetlistBox.ItemsSource is not List<SetlistRow> rows) return;
        _restoringRows = true;
        try
        {
            SetlistBox.Selection.Clear();
            for (int i = 0; i < rows.Count; i++)
                if (wanted.Contains(rows[i].Id)) SetlistBox.Selection.Select(i);
        }
        finally { _restoringRows = false; }
        ShowSetlistButtons();
        if (focus && SetlistBox.SelectedIndex >= 0)
        {
            SetlistBox.ScrollIntoView(SetlistBox.SelectedIndex);
            SetlistBox.UpdateLayout();
            (SetlistBox.ContainerFromIndex(SetlistBox.SelectedIndex) ?? SetlistBox).Focus();
        }
    }

    private void DuplicateListed()
    {
        var selected = SelectedTunes();
        if (selected.Count == 0) return;
        var list = _document.Mix.Setlist;
        int position = list.IndexOf(selected[^1]) + 1;
        var copies = selected.Select(Mix.NewEntry).ToList();
        _document.Edit(() => list.InsertRange(position, copies), $"Duplicate {copies.Count} setlist entries");
        foreach (var clip in copies)
            if (clip.Analysis is null) _ = _document.MeasureGrid(clip);
        MarkBlock(copies.Select(c => c.Id), true);
    }

    private void StepListed(int direction)
    {
        var list = _document.Mix.Setlist;
        var chosen = MarkedIds().ToHashSet();
        if (chosen.Count == 0) return;
        _document.Edit(() =>
        {
            // A discontiguous selection moves in place, without collapsing its gaps.
            for (int i = direction > 0 ? list.Count - 2 : 1; i >= 0 && i < list.Count; i -= direction)
            {
                int next = i + direction;
                if (chosen.Contains(list[i].Id) && !chosen.Contains(list[next].Id))
                    (list[i], list[next]) = (list[next], list[i]);
            }
        }, "Reorder setlist");
        MarkBlock(chosen, true);
    }

    internal void DropBlock(string[] ids, int boundary)
    {
        var chosen = ids.ToHashSet();
        var list = _document.Mix.Setlist;
        var block = list.FindAll(c => chosen.Contains(c.Id));
        if (block.Count == 0 || block.Count != chosen.Count) return;
        int place = list.Take(boundary).Count(c => !chosen.Contains(c.Id));
        _document.Edit(() =>
        {
            list.RemoveAll(c => chosen.Contains(c.Id));
            list.InsertRange(place, block);
        }, "Move setlist block");
        MarkBlock(chosen, true);
    }

    private void ShowBlockMenu(int count)
    {
        var menu = new ContextMenu();
        void Add(string title, Action run)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Add($"Edit {count} tunes…", EditBlock);
        if (count < _document.Mix.Setlist.Count) Add("Preview move…", () => PreviewMove(MarkedIds()));
        Add("Move up", () => StepListed(-1));
        Add("Move down", () => StepListed(1));
        Add("Duplicate block", DuplicateListed);
        Add("Copy or move between setlists…", ManageSetlists);
        Add("Add to mix", PutListed);
        Add("Remove from setlist", DropListed);
        Menu = menu;
        menu.Open(SetlistBox);
    }

    private void EditBlock()
    {
        var chosen = SelectedTunes();
        if (chosen.Count < 2) return;
        var dialog = PanelWindow("Edit selected tunes", 480);
        static ComboBox Choice(string name, params string[] items) => new()
        {
            Name = name, ItemsSource = items, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var length = Choice("BlockLength", "Keep each length", "Use project setting", "Whole tune", "Limit in seconds");
        var seconds = new TextBox { Name = "BlockSeconds", Text = "60", IsVisible = false, MaxLength = 4, PlaceholderText = "1 to 3600 seconds" };
        var pin = Choice("BlockPin", "Keep pins", "Pin positions in Best order", "Unpin positions");
        var level = Choice("BlockLevel", "Keep loudness choices", "Exclude from loudness matching", "Follow project loudness setting");
        var tempo = Choice("BlockTempo", "Keep each tempo policy", "Protect original tempo", "Allow automatic tempo changes");
        string[] limits = ["Keep each", "Inherit", .. Enumerable.Range(0, 100).Select(n => $"{n}%")];
        var down = Choice("BlockDown", limits);
        var up = Choice("BlockUp", limits);
        static StackPanel Direction(string label, ComboBox side)
        {
            side.MaxDropDownHeight = 208;
            return new StackPanel { Width = 194, Spacing = 4, Children = { new TextBlock { Text = label }, side } };
        }
        var directions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 16,
            Children = { Direction("Slower by at most", down), Direction("Faster by at most", up) }
        };
        bool SkipTempo(Clip c) => c.Locked || c.LockTransition || _links.Entries.GetValueOrDefault(c.Id)?.Locked == true ||
            tempo.SelectedIndex == 0 && c.ProtectTempo;
        const string guidance = "Setlist only. Use Update mix to change the timeline.";
        var hint = new TextBlock { Text = guidance, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = "Apply", IsDefault = true, Classes = { "accent" } };
        void Validate()
        {
            bool valid = length.SelectedIndex != 3 || (int.TryParse(seconds.Text, out int limit) && limit is >= 1 and <= 3600);
            int skip = chosen.Count(SkipTempo);
            hint.Text = !valid ? "Enter 1 to 3600 seconds of source music." :
                (tempo.SelectedIndex > 0 || down.SelectedIndex > 0 || up.SelectedIndex > 0
                    ? $"Tempo policy applies to {chosen.Count - skip} tunes · {skip} protected. " : "") + guidance;
            directions.IsEnabled = tempo.SelectedIndex != 1;
            hint.Foreground = Brush.Parse(valid ? Colours.Text : Colours.Warning);
            apply.IsEnabled = valid;
        }
        length.SelectionChanged += (_, _) => { seconds.IsVisible = length.SelectedIndex == 3; Validate(); };
        seconds.TextChanged += (_, _) => Validate();
        foreach (var choice in new[] { tempo, down, up }) choice.SelectionChanged += (_, _) => Validate();
        apply.Click += (_, _) =>
        {
            int cap = 0;
            if (length.SelectedIndex == 3 && (!int.TryParse(seconds.Text, out cap) || cap is < 1 or > 3600))
            {
                Validate();
                seconds.Focus();
                return;
            }
            if (!_document.Mix.Setlist.ToHashSet().IsSupersetOf(chosen)) { dialog.Close(); return; }
            static int? Side(ComboBox box, int? previous) => box.SelectedIndex switch
            {
                <= 0 => previous, 1 => null, int i => i - 2
            };
            _document.Edit(() =>
            {
                foreach (var clip in chosen)
                {
                    if (length.SelectedIndex > 0) clip.MaxSeconds = length.SelectedIndex == 1 ? null : cap;
                    if (pin.SelectedIndex > 0) clip.Pinned = pin.SelectedIndex == 1;
                    if (level.SelectedIndex > 0) clip.SkipLeveling = level.SelectedIndex == 1;
                    if (SkipTempo(clip) || tempo.SelectedIndex == 0 && down.SelectedIndex == 0 && up.SelectedIndex == 0)
                        continue;
                    bool protect = tempo.SelectedIndex == 1;
                    var bounds = protect ? clip.Directional : new TempoBounds(
                        Side(down, clip.Directional?.Down), Side(up, clip.Directional?.Up));
                    Blend.SetListTempoPolicy(clip, protect, clip.TempoLimit,
                        bounds is { Down: null, Up: null } ? null : bounds);
                }
            }, $"Edit {chosen.Count} setlist entries");
            dialog.Close();
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8, Children =
            {
                new TextBlock { Text = $"{chosen.Count} selected tunes", FontWeight = FontWeight.SemiBold },
                length, seconds, pin, level, tempo, directions,
                new TextBlock { Text = "Inherit uses the tune or project limit. 0% blocks that direction.", TextWrapping = TextWrapping.Wrap },
                hint, DialogButtons(dialog, "Cancel", apply)
            }
        }};
        _ = dialog.ShowDialog(this);
    }
}
