using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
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
        var graph = Part<DjStyleGraph>("DjGraph");
        var apply = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Apply");
        Check("three ranked DJ alternatives fit together with context and mono checks",
            WaitFor(() => apply.IsEnabled, 10) && Part<TextBlock>("DjRank").Text == "1 / 3"
            && Inside(Part<Button>("DjCheck"), dialog) && Inside(Part<CheckBox>("DjMono"), dialog));
        var winner = graph.Alternative;
        dialog.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        dialog.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Wait(0.1);
        Check("right arrow selects the next private draft",
            graph.Alternative != winner && Part<TextBlock>("DjRank").Text == "2 / 3" && document.Snapshot == origin);
        Activate(dialog, "‹ Previous");
        Check("previous returns to the winning handover", graph.Alternative == winner);
        Picture("516-alternatives", dialog);
        var style = Part<ComboBox>("DjStyle");
        style.SelectedItem = "Groove Transfer";
        Part<ComboBox>("DjMode").SelectedIndex = (int)DjMode.Creative;
        Part<CheckBox>("DjProtect").IsChecked = true;
        WaitFor(() => apply.IsEnabled, 10);
        Wait(0.15);
        Check("DJ editor fits the compact workspace and preserves the timeline until Apply",
            Inside(Part<DjStyleGraph>("DjGraph"), dialog) && Inside(apply, dialog) && apply.IsEnabled
            && style.ItemCount == 9 && document.Snapshot == origin);
        Picture("515-dj-style", dialog);
        if (graph.Alternative is { } choice)
        {
            double? swap = choice.Choice.BassAt;
            Point At(double part) => graph.TranslatePoint(new Point(132 + (graph.Bounds.Width - 140) * part, 15), dialog)!.Value;
            dialog.MouseDown(At(swap ?? 0.5), MouseButton.Left);
            dialog.MouseMove(At(0.251), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
            dialog.MouseUp(At(0.251), MouseButton.Left, RawInputModifiers.Shift);
            Check("the bass handle snaps to the second quarter without changing the mix",
                choice.Choice.BassAt == 0.25 && choice.Choice.BassAt != swap && document.Snapshot == origin);
            Activate(dialog, "Reset part");
            Check("the bass-only reset restores the generated position", choice.Choice.BassAt == swap);
            var voices = Part<ComboBox>("DjPart");
            int loop = voices.Items.Cast<string>().ToList().FindIndex(s => s.Contains("loop"));
            Check("the loop has a direct beat count editor", loop >= 0);
            if (loop >= 0)
            {
                voices.SelectedIndex = loop;
                var length = Part<ComboBox>("DjLength");
                length.SelectedIndex = 0;
                Part<CheckBox>("DjMute").IsChecked = true;
                Wait(0.1);
                Check("voice length and preview mute are independent of Apply",
                    choice.Edited && choice.HasMutes && Inside(length, dialog) && document.Snapshot == origin);
                Picture("516-dj-edit", dialog);
            }
        }
        Activate(dialog, "Apply");
        Wait(0.1);
        Check("manual style, lock and project mode take effect together",
            !dialog.IsVisible && document.Mix.Clips[1].FadeIn?.Dj?.Style == "Groove Transfer" &&
            document.Mix.Clips[1].LockTransition && document.Options.Mode == DjMode.Creative &&
            !document.Mix.Clips[0].Tracks.Any(t => t.Mute));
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
