using Avalonia.Controls;
using Avalonia.VisualTree;

internal static partial class GuiChecks
{
    private static void CheckPreview513(Window dialog)
    {
        var interval = dialog.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PreviewInterval");
        var level = dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "PreviewLevel");
        Check($"{dialog.Title} offers compact A/B and independent level matching",
            Inside(interval, dialog) && Inside(level, dialog) && interval.SelectedIndex == 0 &&
            interval.Items.OfType<string>().SequenceEqual(["Manual", "2 bars", "4 bars", "8 bars", "16 bars"]));
        interval.SelectedIndex = 1;
        level.IsChecked = true;
    }
}
