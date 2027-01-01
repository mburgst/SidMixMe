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
        var focus = Part<ComboBox>("DjPart");
        focus.SelectedIndex = focus.ItemCount - 1;
        dialog.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        dialog.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Wait(0.1);
        Check("right arrow selects the next private draft",
            graph.Alternative != winner && Part<TextBlock>("DjRank").Text == "2 / 3" && document.Snapshot == origin);
        Activate(dialog, "‹ Previous");
        Check("previous returns to the winning handover", graph.Alternative == winner);
        Check("switching takes retains focus on the same incoming voice",
            focus.SelectedItem is string part && part.StartsWith("In · V3", StringComparison.Ordinal));
        focus.SelectedIndex = 0;
        Picture("516-alternatives", dialog);
        if (winner != null)
        {
            Activate(dialog, "Events…");
            Wait(0.15);
            var events = dialog.OwnedWindows.Single(w => w.Title?.StartsWith("DJ events and ratings", StringComparison.Ordinal) == true);
            var list = events.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "DjEvents");
            Check("the musical events and voice isolation controls fit and keep the original mix untouched",
                list.ItemCount >= 3 && Inside(list, events) && events.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Content is string).All(b => Inside(b, events)) && document.Snapshot == origin);
            Picture("517-dj-events", events);
            var bars = events.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "DjBars");
            bars.IsChecked = true;
            Wait(0.1);
            Check("each bar has a fit and reason with compact controls at 960 x 600",
                list.ItemCount == winner.Beats / 4 && Inside(bars, events) &&
                events.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string)
                    .All(b => Inside(b, events)) && document.Snapshot == origin);
            Picture("518-dj-bars", events);
            var ruler = events.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "DjEventRuler");
            var point = ruler.TranslatePoint(new Point(ruler.Bounds.Width * 0.9 / list.ItemCount, 16), events)!.Value;
            events.MouseDown(point, MouseButton.Left);
            events.MouseUp(point, MouseButton.Left);
            Check("the second half of the first bar selects that bar", list.SelectedIndex == 0);
            Activate(events, "Stop");
            // Make the same melody sound on both decks. The first and last
            // bars must keep their absolute positions when rows are filtered.
            var outCurve = winner.Left.Tracks[2].Volume;
            var inCurve = winner.Right.Tracks[2].Volume;
            var entry = winner.Entry;
            bars.IsChecked = false;
            winner.Left.Tracks[2].Volume = new();
            winner.Right.Tracks[2].Volume = new();
            winner.Right.FadeIn = entry with { Dj = winner.Choice with { Guide = 3 } };
            bars.IsChecked = true;
            var filter = events.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "DjConflicts");
            filter.IsChecked = true;
            Wait(0.1);
            var conflicts = winner.Bars().Where(r => r.Conflict).ToArray();
            int start = list.SelectedIndex;
            list.Focus();
            events.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
            events.KeyReleaseQwerty(PhysicalKey.F3, RawInputModifiers.None);
            Check("F3 steps through conflicts in source order at 960 x 600",
                conflicts.Length > 1 && list.ItemCount == conflicts.Length && Inside(filter, events) &&
                list.SelectedIndex == (start + 1) % conflicts.Length);
            events.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
            events.KeyReleaseQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
            Check("Shift+F3 returns to the preceding conflict", list.SelectedIndex == start);
            int soft = Array.FindIndex(conflicts, winner.CanSoften);
            Check("a masking clash can be auditioned", soft >= 0);
            if (soft >= 0)
            {
                list.SelectedIndex = soft;
                var old = winner.Mix.ToJson();
                Activate(events, "Soften clash");
                Wait(0.1);
                var actions = events.GetVisualDescendants().OfType<Button>().Where(b =>
                    b.Name is "DjBarBefore" or "DjBarAfter" or "DjBarKeep" or "DjBarDiscard").ToArray();
                var ready = actions.Count(b => Inside(b, events)) == 4;
                Check("a bar audition offers A/B, keep and discard without editing the timeline",
                    ready && !list.IsEnabled && winner.Mix.ToJson() != old && document.Snapshot == origin);
                if (ready)
                {
                    Activate(events, "A · Before");
                    Activate(events, "B · Softer");
                    Picture("519-bar-ab", events);
                    Activate(events, "Stop");
                    Activate(events, "Discard");
                    Check("discard rolls back just the private bar edit", list.IsEnabled && winner.Mix.ToJson() == old);
                    Activate(events, "Soften clash");
                    Activate(events, "Keep bar");
                    Check("accepting the correction keeps only the private change",
                        winner.Mix.ToJson() != old && document.Snapshot == origin);
                    Activate(events, "Undo bar");
                    Check("undo remains available after keeping a correction", winner.Mix.ToJson() == old);
                }
            }
            winner.Left.Tracks[2].Volume = outCurve;
            winner.Right.Tracks[2].Volume = inCurve;
            winner.Right.FadeIn = entry;
            Activate(events, "Close");
            Wait(0.08);
            Activate(dialog, "Check in mix…");
            Wait(0.15);
            var compare = dialog.OwnedWindows.Single(w => w.Title?.StartsWith("Check in mix", StringComparison.Ordinal) == true);
            var buttons = compare.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("ContextTake") == true).ToArray();
            Check("the full-mix comparison fits the original and all three drafts at 960 x 600",
                buttons.Length == 4 && buttons.All(b => Inside(b, compare)) &&
                compare.GetVisualDescendants().OfType<Button>().Where(b => b.Name is "ContextHear" or "ContextCancel")
                    .Count(b => Inside(b, compare)) == 2);
            Picture("517-dj-context", compare);
            var gains = MainWindow.BlindGains([new(-12, -2, 0, []), new(-18, -3, 0, []), new(null, -60, 0, [])]);
            Check("blind comparison only attenuates louder takes, leaving silence alone",
                Math.Abs(20 * Math.Log10(gains[0]) + 6) < 1e-6 && gains[1] == 1 && gains[2] == 1);
            var blind = compare.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ContextBlind");
            var checking = compare.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ContextCancel");
            bool measured = WaitFor(() => !checking.IsEnabled, 180) && blind.IsEnabled;
            Check("all four exact measurements can enter a blind comparison", measured && Inside(blind, compare));
            if (measured)
            {
                Activate(compare, "Blind…");
                Wait(0.1);
                var test = compare.OwnedWindows.Single(w => w.Title?.StartsWith("Blind comparison", StringComparison.Ordinal) == true);
                var anonymous = test.GetVisualDescendants().OfType<Button>().Where(button => button.Name?.StartsWith("BlindTake") == true).ToArray();
                var report = test.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "BlindResults");
                var matched = test.GetVisualDescendants().OfType<CheckBox>().Single(t => t.Name == "BlindLevel");
                Check("blind letters and optional preview-only level matching fit without revealing identities",
                    anonymous.Select(t => t.Content).SequenceEqual(new object[] { "A", "B", "C", "D" }) &&
                    anonymous.All(button => Inside(button, test)) && matched.IsChecked == true && Inside(matched, test) &&
                    string.IsNullOrEmpty(report.Text));
                Picture("519-blind", test);
                matched.IsChecked = false;
                Activate(test, "B");
                Activate(test, "Favourite & reveal");
                Wait(0.1);
                Check("reveal identifies every draft exactly once and preserves the main mix",
                    report.Text?.Split('\n').Length == 4 && Inside(report, test) &&
                    new[] { "Current", "Draft 1", "Draft 2", "Draft 3" }.All(t => report.Text?.Contains(t) == true)
                    && document.Snapshot == origin);
                Picture("519-reveal", test);
                Activate(test, "Close");
                Wait(0.08);
            }
            Activate(compare, "Close");
            Wait(0.08);
        }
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
                var keep = Part<CheckBox>("DjKeep");
                keep.IsChecked = true;
                Wait(0.08);
                Check("keeping a loop deactivates length changes and leaves the timeline alone",
                    !length.IsEnabled && keep.IsChecked == true && Inside(keep, dialog) &&
                    Inside(Part<Button>("DjRelease"), dialog) && document.Snapshot == origin);
                Picture("518-dj-kept", dialog);
                Activate(dialog, "Release parts");
                Check("releasing parts restores the loop editor", keep.IsChecked == false && length.IsEnabled);
                var unchanged = choice.Mix.ToJson();
                Activate(dialog, "Re-evaluate");
                Wait(0.15);
                var scored = dialog.OwnedWindows.Single(w => w.Title?.StartsWith("DJ events and ratings", StringComparison.Ordinal) == true);
                var grades = scored.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Name == "DjGrades");
                Check("re-evaluation compares the actual manual take without regenerating the alternatives",
                    grades.Children.Count == 3 && Inside(grades, scored) && Part<TextBlock>("DjProof").Text?.Contains("Pattern fit") == true &&
                    choice == graph.Alternative && choice.Mix.ToJson() == unchanged && choice.HasMutes && document.Snapshot == origin);
                Picture("517-dj-grades", scored);
                Activate(scored, "Close");
                Wait(0.08);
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
