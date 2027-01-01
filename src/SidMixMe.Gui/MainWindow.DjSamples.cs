using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    internal void EditDjSample(Clip sample) => _ = ChooseDjSample(this, _document.Mix, sample);

    private async Task<Clip?> ChooseDjSample(Window owner, Mix mix, Clip sample)
    {
        if (_document.IsEditing || sample.Sample is not { } link) return null;
        int index = mix.Clips.IndexOf(sample);
        if (index < 0 || mix.Decks.FirstOrDefault(c => c.Id == link.HostId) is not { } host)
        {
            Say("The host tune for this sample is missing.");
            return null;
        }
        if (sample.Locked || sample.LockTransition || Blend.Protected(mix).Contains(host))
        {
            Say("Unlock the sample and its host transition first.");
            return null;
        }

        long revision = _document.Revision;
        using var session = new DraftLoop(_document);
        var dialog = PanelWindow("Edit DJ sample", 644);
        var decks = mix.Decks.Where(c => c != host).ToArray();
        var original = DjMix.SampleInfo(sample);
        static string Short(string text) => text.Length <= 26 ? text : text[..25] + "…";
        static TextBlock Line(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        static ComboBox Selector(string name, string[] items, int selected = 0) => new()
        {
            Name = name, ItemsSource = items, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var source = Selector("SampleSource", ["Any source", .. decks.Select(c => $"{Short(c.Title)} · #{c.Song}")]);
        int voices = decks.Select(c => c.OscillatorCount).DefaultIfEmpty(3).Max();
        var voice = Selector("SampleVoice", ["Any", .. Enumerable.Range(1, voices).Select(v => $"V{v}")]);
        double[] lengths = [0.5, 0.75, 1, 1.5, 2];
        var length = Selector("SampleBars", ["½ bar", "¾ bar", "1 bar", "1½ bars", "2 bars"], 2);
        var repeats = Selector("SamplePlays", [.. Enumerable.Range(2, 7).Select(n => $"× {n}")],
            Math.Clamp(original.Plays, 2, 8) - 2);
        var filters = new Grid { ColumnDefinitions = new("*,90,100,86"), ColumnSpacing = 8 };
        void AddFilter(int column, string title, ComboBox control)
        {
            var pair = new StackPanel { Spacing = 3, Children = { Line(title), control } };
            Grid.SetColumn(pair, column);
            filters.Children.Add(pair);
        }
        AddFilter(0, "Source tune", source);
        AddFilter(1, "Voice", voice);
        AddFilter(2, "Loop", length);
        AddFilter(3, "Plays", repeats);

        var list = new ListBox { Name = "SampleAlternatives", Height = 122 };
        var fit = new TextBlock { Name = "SampleFit", TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        var status = Line("");
        var again = new Button { Content = "Regenerate" };
        var a = new Button { Content = "A · Original" };
        var b = new Button { Content = "B · Alternative" };
        var stop = new Button { Content = "Stop" };
        var apply = new Button { Content = owner == this ? "Replace sample" : "Use in draft", Classes = { "accent" } };
        DjMix.SampleChoice[] choices = [];
        Clip? alternative = null;
        bool changing = false;
        var compare = new PreviewSwitch(session);
        session.Status = s => status.Text = s;
        int Plays() => repeats.SelectedIndex + 2;
        void Listen(bool useB)
        {
            if (alternative == null && useB) return;
            double end = Math.Max(MixPlan.EndOf(sample), alternative == null ? 0 : MixPlan.EndOf(alternative));
            // Use the host grid and identical bounds even when the new sample has a different length.
            PreviewSwitch.Region Region(Clip version)
            {
                var draft = new Mix { Gain = mix.Gain, Clips = [.. mix.Clips] };
                draft.Clips[index] = version.Copy();
                draft.Clips[index].Mute = false;
                return new(draft, sample.Start - 1, end + 1, host);
            }
            compare.Play(useB, Region(sample), alternative == null ? null : Region(alternative));
        }
        void Show()
        {
            if (changing) return;
            int selected = list.SelectedIndex;
            bool available = selected >= 0 && selected < choices.Length;
            b.IsEnabled = apply.IsEnabled = available;
            if (!available)
            {
                session.Stop();
                alternative = null;
                fit.Text = "No safe match. Try a shorter loop, fewer plays or another voice. Regenerate after analysis finishes.";
                return;
            }
            var choice = choices[selected];
            alternative = choice.Build();
            string? key = host.Analysis?.Sections?.At(alternative.Sample!.At)?.Key ?? host.Key;
            string harmony = MusicKey.Fits(key, alternative.Key) && Math.Abs(host.Semitones - alternative.Semitones) < 0.1
                ? $"Key match {alternative.Key} → {key}" : "Percussion only · no confirmed key match";
            string pulse = Math.Abs(choice.BeatOffset) < 0.005 ? "Beat aligned" :
                $"{choice.BeatOffset * 1000:+0;-0} ms off beat";
            string rhythm = $"{pulse} · rate {alternative.Speed - 1:+0.0%;-0.0%;0%}";
            string layer = alternative.Sample!.Layer ? "Layer" : $"Duck V{choice.HostVoice}";
            fit.Text = $"{rhythm} · {harmony}\n{layer} · {choice.Period:0.##} s source × {Plays()} · {choice.Duration:0.##} s in mix";
            if (session.Active) Listen(compare.HearingB);
        }
        void Refresh(bool advance)
        {
            if (source.SelectedIndex < 0 || voice.SelectedIndex < 0 || length.SelectedIndex < 0 || repeats.SelectedIndex < 0) return;
            changing = true;
            int next = advance ? list.SelectedIndex + 1 : 0;
            choices = DjMix.Alternatives(mix, sample, (mix.Options ?? _document.Options).Blend,
                source.SelectedIndex == 0 ? null : decks[source.SelectedIndex - 1],
                voice.SelectedIndex, lengths[length.SelectedIndex], Plays());
            list.ItemsSource = choices.Select(c =>
                $"{Short(c.Source.Title)}  ·  #{c.Source.Song}  ·  {c.Role} V{c.Voice}  ·  {TimelineView.Clock(c.From, true)}").ToArray();
            list.SelectedIndex = choices.Length == 0 ? -1 : next % choices.Length;
            if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedIndex);
            changing = false;
            Show();
        }
        foreach (var filter in new[] { source, voice, length, repeats })
            filter.SelectionChanged += (_, _) => Refresh(false);
        list.SelectionChanged += (_, _) => Show();
        again.Click += (_, _) => Refresh(true);
        a.Click += (_, _) => Listen(false);
        b.Click += (_, _) => Listen(true);
        stop.Click += (_, _) => session.Stop();
        apply.Click += (_, _) =>
        {
            if (alternative == null) return;
            if (revision != _document.Revision || owner == this && mix != _document.Mix || mix.Clips.IndexOf(sample) != index)
            {
                status.Text = "The project changed. Reopen Edit DJ sample.";
                return;
            }
            session.Stop();
            if (owner == this) _document.Edit(() => mix.Clips[index] = alternative, "Replace DJ sample");
            dialog.Close(alternative);
        };

        var title = Line($"At {TimelineView.Clock(sample.Start, true)} on {host.Title}");
        title.FontWeight = FontWeight.SemiBold;
        var current = Line($"A · {Short(sample.Title)} · #{sample.Song} · V{original.Voice} · {original.Length:0.##} s × {original.Plays}");
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                title, current, filters, list, fit, status, compare.Controls,
                DialogButtons(dialog, "Cancel", again, a, b, stop, apply)
            }
        }};
        Refresh(false);
        return await dialog.ShowDialog<Clip?>(owner);
    }
}
