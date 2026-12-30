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
    private string[] _grabbed = [];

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
        var copies = selected.Select(entry =>
        {
            var copy = entry.Copy();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.SourceId = null;
            return copy;
        }).ToList();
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
        Add("Move up", () => StepListed(-1));
        Add("Move down", () => StepListed(1));
        Add("Duplicate block", DuplicateListed);
        Add("Add to mix", PutListed);
        Add("Remove from setlist", DropListed);
        Menu = menu;
        menu.Open(SetlistBox);
    }

    private void EditBlock()
    {
        var chosen = SelectedTunes();
        if (chosen.Count < 2) return;
        var dialog = PanelWindow("Edit selected tunes", 420);
        static ComboBox Choice(string name, params string[] items) => new()
        {
            Name = name, ItemsSource = items, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var length = Choice("BlockLength", "Keep each length", "Use project setting", "Whole tune", "Limit in seconds");
        var seconds = new TextBox { Name = "BlockSeconds", Text = "60", IsVisible = false, MaxLength = 4, PlaceholderText = "1 to 3600 seconds" };
        var pin = Choice("BlockPin", "Keep pins", "Pin positions in Best order", "Unpin positions");
        var level = Choice("BlockLevel", "Keep loudness choices", "Exclude from loudness matching", "Follow project loudness setting");
        const string guidance = "Applies to the setlist only. Use Update mix to change the timeline.";
        var hint = new TextBlock { Text = guidance, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = "Apply", IsDefault = true, Classes = { "accent" } };
        void Validate()
        {
            bool valid = length.SelectedIndex != 3 || (int.TryParse(seconds.Text, out int limit) && limit is >= 1 and <= 3600);
            hint.Text = valid ? guidance : "Enter 1 to 3600 seconds of source music.";
            hint.Foreground = Brush.Parse(valid ? Colours.Text : Colours.Warning);
            apply.IsEnabled = valid;
        }
        length.SelectionChanged += (_, _) => { seconds.IsVisible = length.SelectedIndex == 3; Validate(); };
        seconds.TextChanged += (_, _) => Validate();
        apply.Click += (_, _) =>
        {
            int cap = 0;
            if (length.SelectedIndex == 3 && (!int.TryParse(seconds.Text, out cap) || cap is < 1 or > 3600))
            {
                Validate();
                seconds.Focus();
                return;
            }
            if (!chosen.All(_document.Mix.Setlist.Contains)) { dialog.Close(); return; }
            _document.Edit(() =>
            {
                foreach (var clip in chosen)
                {
                    if (length.SelectedIndex > 0) clip.MaxSeconds = length.SelectedIndex == 1 ? null : cap;
                    if (pin.SelectedIndex > 0) clip.Pinned = pin.SelectedIndex == 1;
                    if (level.SelectedIndex > 0) clip.SkipLeveling = level.SelectedIndex == 1;
                }
            }, $"Edit {chosen.Count} setlist entries");
            dialog.Close();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                new TextBlock { Text = $"{chosen.Count} selected tunes", FontWeight = FontWeight.SemiBold },
                length, seconds, pin, level, hint, DialogButtons(dialog, "Cancel", apply)
            }
        };
        _ = dialog.ShowDialog(this);
    }
}
