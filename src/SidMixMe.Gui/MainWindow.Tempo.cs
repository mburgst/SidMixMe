using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async void TempoAssistant(Clip clip)
    {
        var mix = _document.Mix;
        var options = _document.Options.Blend;
        bool listed = mix.Setlist.Contains(clip);
        bool locked = !listed && Blend.Protected(mix).Contains(clip);
        var dialog = PanelWindow("Tempo assistant", 634);
        using var session = new DraftLoop(_document);
        var compare = new PreviewSwitch(session);
        static TextBlock Label(string text, string colour = Colours.Text) => new()
        {
            Text = text, Foreground = Brush.Parse(colour), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };
        static StackPanel Row(params Control[] controls)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            foreach (var control in controls) row.Children.Add(control);
            return row;
        }
        static string Bpm(double? value) => value is double bpm ? $"{bpm:0.#}" : "—";
        static string Limit(int value) => value == 0 ? "Unlimited" : $"±{value}%";
        var info = Label("", Colours.Accent);
        info.Name = "TempoReading";
        var cause = Label("");
        var hint = Label("", Colours.Warning);
        var policy = new CheckBox { Content = "Protect original tempo", Name = "ProtectTempo", IsChecked = clip.ProtectTempo, IsEnabled = !locked };
        int?[] limits = [null, 0, 3, 6, 10, 15, 20];
        if (!limits.Contains(clip.TempoLimit)) limits = [.. limits, clip.TempoLimit];
        var limit = new ComboBox
        {
            Name = "TempoLimit", Width = 210,
            ItemsSource = limits.Select(n => n is int percent ? Limit(percent) : $"Project · {Limit(options.MaxTempoPercent)}").ToArray(),
            SelectedIndex = Array.IndexOf(limits, clip.TempoLimit)
        };
        var reset = new Button { Content = "Reset automatic", Name = "ResetAutomatic", IsVisible = !listed,
            IsEnabled = !locked && Blend.HasAutomaticTempo(clip) };
        ToolTip.SetTip(reset, "Keep manual tempo and curves. Realign adjacent fades without new glides.");
        var apply = new Button { Content = "Apply", Classes = { "accent" }, IsEnabled = !locked };
        var current = new Button { Content = "A · Current" };
        var proposed = new Button { Content = "B · Edited", IsEnabled = !locked };
        var stop = new Button { Content = "Stop" };
        var status = Label("", Colours.Soft);
        session.Status = s => status.Text = s;
        var sequence = listed ? mix.Setlist : mix.Clips.OrderBy(c => c.Start).ToList();
        int index = sequence.IndexOf(clip);
        var neighbours = sequence.Where((_, i) => Math.Abs(i - index) == 1).ToArray();
        void Advice()
        {
            bool protect = policy.IsChecked == true;
            limit.IsEnabled = !protect && !locked;
            int cap = limits[limit.SelectedIndex] ?? options.MaxTempoPercent;
            double change = protect ? 0 : cap == 0 ? double.PositiveInfinity : cap / 100.0;
            hint.Text = locked ? "Unlock the tune or transition to edit its tempo."
                : protect ? "Applying protection removes manual and automatic tempo changes. Undo restores them."
                : listed ? "These settings apply when you make the mix."
                : "Limits apply to automatic changes. Manual tempo edits stay in place.";
            if (clip.Directional is { } bounds && !protect)
                hint.Text += limits[limit.SelectedIndex] == clip.TempoLimit ? $"  Directional limits {bounds.Describe(cap)}." :
                    "  Changing this limit replaces separate limits for slowing down and speeding up.";
            if (locked || clip.Bpm is not double own) return;
            foreach (var other in neighbours)
            {
                if (other.Bpm is not double adjacent) continue;
                double ratio = Beats.Fold(own / adjacent);
                var otherCap = other.TempoLimits(options.MaxTempoPercent);
                var ownBounds = limit.SelectedIndex == Array.IndexOf(limits, clip.TempoLimit) && !protect ?
                    clip.TempoLimits(options.MaxTempoPercent) : (change, change);
                bool clash = ratio * (1 - ownBounds.Item1) > 1 + otherCap.Up || 1 - otherCap.Down > ratio * (1 + ownBounds.Item2);
                if (!clash && Math.Abs(Math.Log2(ratio)) <= 0.24) continue;
                hint.Text += $"\n{own:0.#} and {adjacent:0.#} BPM · {(clash ? "No shared tempo" : "Large change")}. Try a free fade or a bridge near {own / Math.Sqrt(ratio):0.#} BPM.";
                break;
            }
        }
        void Changed()
        {
            if (limit.SelectedIndex < 0) return;
            Advice();
            if (session.Active) Hear(compare.HearingB);
        }
        policy.IsCheckedChanged += (_, _) => Changed();
        limit.SelectionChanged += (_, _) => Changed();
        Advice();
        PreviewSwitch.Region Region(bool edited)
        {
            // A setlist has no timeline yet. Render a local handover on either side of the row.
            Mix draft;
            Clip target;
            if (listed)
            {
                var entries = sequence.Where((_, i) => Math.Abs(i - index) <= 1).Select(c => c.Copy()).ToList();
                draft = new Mix { Setlist = entries, Gain = mix.Gain };
                if (edited) Blend.SetTempoPolicy(draft, entries.Single(c => c.Id == clip.Id),
                    policy.IsChecked == true, limits[limit.SelectedIndex], options, Bounds());
                draft.Clips = AutoMix.Build(entries, _document.Options).Clips;
                target = draft.Clips.First(c => c.SourceId == clip.Id && c.Sample is null);
            }
            else
            {
                draft = edited ? mix.WorkingCopy() : mix;
                target = draft.Clips[mix.Clips.IndexOf(clip)];
                if (edited) Blend.SetTempoPolicy(draft, target, policy.IsChecked == true, limits[limit.SelectedIndex], options, Bounds());
            }
            var (from, to) = PreviewRange(target);
            if (!listed && _cursor > clip.Start + 0.05 && MixDocument.PositionIn(clip, _cursor) is double position)
            {
                double at = MixDocument.PlaceOf(target, Math.Clamp(position, target.In, target.Out));
                from = Math.Max(0, at - 4);
                to = Math.Min(AutoMix.Duration(draft.Clips), at + 12);
            }
            else if (target.FadeIn == null && target.FadeOut is { } exit)
            {
                from = Math.Max(0, MixDocument.PlaceOf(target, exit.From) - 4);
                to = MixDocument.PlaceOf(target, exit.To) + 4;
            }
            return new(draft, from, to, target);
        }
        void Hear(bool useB) => compare.Play(useB, Region(false), locked ? null : Region(true));
        current.Click += (_, _) => Hear(false);
        proposed.Click += (_, _) => Hear(true);
        stop.Click += (_, _) => session.Stop();
        void Update()
        {
            double? position = listed ? null : MixDocument.PositionIn(clip, _cursor);
            var reading = TempoReading.At(clip, position ?? clip.In);
            info.Text = $"Original  {Bpm(reading.Original)}     Base  {Bpm(reading.Base)}     Now  {Bpm(reading.Current)}     Target  {Bpm(reading.Target)} BPM";
            cause.Text = $"{(position.HasValue ? "Playhead" : "Tune start")}  ·  {reading.Factor - 1:+0.0%;-0.0%;0%}  ·  {reading.Cause}";
        }
        Update();
        reset.Click += (_, _) =>
        {
            session.Stop();
            _document.Edit(() => Blend.ResetAutomatic(mix, clip, options), "Reset automatic tempo");
            dialog.Close();
        };
        TempoBounds? Bounds() => limits[limit.SelectedIndex] == clip.TempoLimit ? clip.Directional : null;
        apply.Click += (_, _) =>
        {
            session.Stop();
            bool protect = policy.IsChecked == true;
            var selected = limits[limit.SelectedIndex];
            var bounds = Bounds();
            _document.Edit(() =>
            {
                Blend.SetTempoPolicy(mix, clip, protect, selected, options, bounds);
                // Keep the linked row consistent for future rebuilds.
                if (!listed && clip.SourceId is { } source && mix.Setlist.Find(c => c.Id == source && c.Song == clip.Song && c.File == clip.File) is { } entry)
                {
                    Blend.SetTempoPolicy(mix, entry, protect, selected, options, bounds);
                    if (mix.AppliedSetlist?.Choices.GetValueOrDefault(source) is { } used)
                        mix.AppliedSetlist.Choices[source] = used with { TempoLimit = selected, Directional = bounds, ProtectTempo = protect ? true : null };
                }
            }, "Tempo assistant");
            dialog.Close();
        };
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 12, Children =
                {
                    new TextBlock { Text = clip.Title, FontSize = 17, TextTrimming = TextTrimming.CharacterEllipsis },
                    info, cause,
                    Row(Label("Automatic limit"), limit), policy, hint,
                    Row(Label("●  Manual curve", "#5CE1FF"), Label("■  Automatic glide", Colours.Warning), Label("Timeline mode 3", Colours.Soft)),
                    Row(current, proposed, stop, compare.Controls), status,
                    DialogButtons(dialog, "Cancel", reset, apply)
                }
            }
        };
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        refresh.Tick += (_, _) => Update();
        if (!listed) refresh.Start();
        try { await dialog.ShowDialog(this); }
        finally { refresh.Stop(); }
    }
}
