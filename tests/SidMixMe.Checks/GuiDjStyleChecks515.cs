using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using SidMixMe.Gui;
using SidMixMe.Mixing;

internal static partial class GuiChecks
{
    private static void DjStyle515(MixDocument document)
    {
        Size size = _window.ClientSize;
        _window.Width = 960;
        _window.Height = 600;
        Wait(0.1);
        string before = document.Snapshot;
        string file = document.Mix.Clips[0].File;
        var a = DjChecks515.Pulse(file, "Outgoing");
        var b = DjChecks515.Pulse(file, "Incoming");
        b.Start = 32;
        b.Lane = 1;
        document.Edit(() =>
        {
            document.Mix.Clips = [a, b];
            document.Mix.Options = new AutoMixOptions(Bars: 8, DjMix: true);
        });
        document.Select(b);
        string origin = document.Snapshot;
        _window.ShowDjEditor();
        var dialog = Dialog("DJ style editor");
        T Part<T>(string name) where T : Control =>
            dialog.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        var style = Part<ComboBox>("DjStyle");
        style.SelectedItem = "Groove Transfer";
        Part<ComboBox>("DjMode").SelectedIndex = (int)DjMode.Creative;
        Part<CheckBox>("DjProtect").IsChecked = true;
        Wait(0.15);
        var apply = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Apply");
        Check("DJ editor fits the compact workspace and preserves the timeline until Apply",
            Inside(Part<DjStyleGraph>("DjGraph"), dialog) && Inside(apply, dialog) && apply.IsEnabled
            && style.ItemCount == 9 && document.Snapshot == origin);
        Picture("515-dj-style", dialog);
        Activate(dialog, "Apply");
        Wait(0.1);
        Check("manual style, lock and project mode take effect together",
            !dialog.IsVisible && document.Mix.Clips[1].FadeIn?.Dj?.Style == "Groove Transfer" &&
            document.Mix.Clips[1].LockTransition && document.Options.Mode == DjMode.Creative);
        if (dialog.IsVisible) dialog.Close();
        else document.Undo();
        Check("one Undo restores the previous DJ handover and mode", document.Snapshot == origin);
        document.Undo();
        Check("DJ editor checks restore the previous timeline", document.Snapshot == before);
        _window.Width = size.Width;
        _window.Height = size.Height;
        Wait(0.1);
    }
}
