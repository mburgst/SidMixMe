using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private void ShowHistory()
    {
        if (_document.IsEditing) return;
        var history = _document.History;
        var revision = _document.Revision;
        var dialog = PanelWindow("Edit history", 484);
        var list = new ListBox
        {
            Name = "HistoryStates", Height = Math.Min(292, ClientSize.Height - 215),
            ItemsSource = history.Rows().ToArray(), SelectedIndex = history.Past
        };
        var detail = new TextBlock { Foreground = Brush.Parse(Colours.Soft), TextWrapping = TextWrapping.Wrap };
        var restore = new Button { Content = "Go to state", Classes = { "accent" }, IsDefault = true };
        void Update()
        {
            int steps = list.SelectedIndex - history.Past;
            restore.IsEnabled = list.SelectedIndex >= 0 && steps != 0;
            detail.Text = steps == 0 ? "●  Current state. Pick a step to undo or redo several changes."
                : $"{(steps < 0 ? "Undo" : "Redo")} {Math.Abs(steps)} {(Math.Abs(steps) == 1 ? "change" : "changes")}. You can return until your next edit.";
        }
        void Go()
        {
            if (restore.IsEnabled && list.SelectedItem is EditHistory.Row row && revision == _document.Revision)
            {
                dialog.Close();
                _document.JumpHistory(row.Offset);
                Timeline.Focus();
            }
        }
        list.SelectionChanged += (_, _) => Update();
        restore.Click += (_, _) => Go();
        list.DoubleTapped += (_, e) => { if (e.Source is Control { DataContext: EditHistory.Row }) Go(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                new TextBlock { Text = $"Edit history   ·   {history.Past + history.Future} steps   ·   {history.Bytes / 1024d:N0} KiB",
                    FontWeight = FontWeight.SemiBold },
                list, detail, DialogButtons(dialog, "Close", restore)
            }
        };
        Update();
        dialog.Opened += (_, _) => { list.ScrollIntoView(list.SelectedIndex); list.Focus(); };
        _ = dialog.ShowDialog(this);
    }
}
