using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private sealed record BlindTake(int Index, string Label, Clip Target, MixInspection Audio, MixRange Range, DjAlternative? Draft);

    // All takes are measured in the full arrangement. Attenuate to the
    // quietest take, allowing peak headroom on every version. Silence has
    // no useful LUFS value and should never amplify the other takes.
    internal static double[] BlindGains(IReadOnlyList<MasterReport> reports)
    {
        double target = reports.Where(r => r.Lufs.HasValue)
            .Select(r => r.Lufs!.Value + Math.Min(0, MasterReport.CeilingDb - r.TruePeakDb))
            .DefaultIfEmpty().Min();
        return [.. reports.Select(r => r.Lufs is double lufs ? Math.Pow(10, (target - lufs) / 20) : 1)];
    }

    private async Task<int?> CompareBlind(Window owner, BlindTake[] takes)
    {
        Random.Shared.Shuffle(takes);
        var dialog = PanelWindow("Blind comparison", 608);
        var selectors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var description = new TextBlock { Text = "Switch letters to compare the same musical passage. Choose your favourite to reveal all styles and ratings.",
            TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var results = new TextBlock { Name = "BlindResults", MinHeight = 85, TextWrapping = TextWrapping.Wrap };
        var level = new CheckBox { Content = "Match level", Name = "BlindLevel", IsChecked = true };
        var mono = new CheckBox { Content = "Mono" };
        var place = new ComboBox { Width = 112, ItemsSource = new[] { "Entry", "Middle", "Exit" }, SelectedIndex = 0 };
        var play = new Button { Content = "Hear selection" };
        var stop = new Button { Content = "Stop", IsEnabled = false };
        var reveal = new Button { Content = "Favourite & reveal", Name = "BlindReveal", Classes = { "accent" } };
        var use = new Button { Content = "Select draft", Name = "BlindUse", IsEnabled = false };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var gains = BlindGains(takes.Select(t => t.Audio.Report).ToArray());
        var buttons = takes.Select((_, i) => new Button { Name = $"BlindTake{i}", Content = Letter(i), Width = 58 }).ToArray();
        using var session = new InspectionLoop(_document, stop, mono, text => status.Text = text);
        int selected = 0;
        int? chosen = null;
        static string Letter(int i) => ((char)('A' + i)).ToString();

        void Hear()
        {
            var t = takes[selected];
            var fade = t.Target.FadeIn;
            double offset = place.SelectedIndex / 2.0;
            double at = fade == null ? t.Target.Start :
                MixDocument.PlaceOf(t.Target, fade.From + (fade.To - fade.From) * offset);
            double from = Math.Max(t.Range.From, at - 2), to = Math.Min(t.Range.To, at + 3);
            session.Hear(t.Audio, from, to, ComparePoint.For(t.Target, t.Range.To), Letter(selected),
                level.IsChecked == true ? gains[selected] : 1);
        }

        void Select(int index)
        {
            selected = index;
            for (int i = 0; i < buttons.Length; i++) buttons[i].IsEnabled = i != index;
            status.Text = $"Selected {Letter(index)}   ·   Full mix   ·   Level matching affects listening only.";
            use.IsEnabled = !reveal.IsEnabled && takes[index].Draft != null;
            if (session.CanContinue()) Hear();
        }

        foreach (var (i, button) in buttons.Index())
        {
            button.Click += (_, _) => Select(i);
            selectors.Children.Add(button);
        }
        Select(0);
        play.Click += (_, _) => Hear();
        level.IsCheckedChanged += (_, _) => { if (session.CanContinue()) Hear(); };
        place.SelectionChanged += (_, _) => { if (session.CanContinue()) Hear(); };
        reveal.Click += (_, _) =>
        {
            reveal.IsEnabled = false;
            description.Text = $"Your favourite is {Letter(selected)}. Select a draft to return to it in the editor. The timeline stays unchanged.";
            results.Text = string.Join("\n", takes.Select((t, i) =>
            {
                string fit = t.Draft is { } draft ? $"  ·  Fit {draft.Evaluate().Draft.Overall}/100" : "";
                string style = t.Target.FadeIn?.Dj?.Style ?? "Timeline";
                return $"{Letter(i)}  ·  {t.Label}  ·  {style}{fit}  ·  {t.Audio.Report.Issues.Count} warnings";
            }));
            use.IsEnabled = takes[selected].Draft != null;
        };
        use.Click += (_, _) => { chosen = takes[selected].Index; dialog.Close(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10, Children =
            {
                description, selectors, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { place, play, stop, level, mono } }, status, results, DialogButtons(dialog, "Close", reveal, use)
            }
        };
        await dialog.ShowDialog(owner);
        return chosen;
    }
}
