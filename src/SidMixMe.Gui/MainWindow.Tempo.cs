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
        bool locked = listed ? clip.Locked || clip.LockTransition || _links.Entries.GetValueOrDefault(clip.Id)?.Locked == true
            : Blend.Protected(mix).Contains(clip);
        var dialog = PanelWindow("Tempo assistant", 714);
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
        var sequence = listed ? mix.Setlist : mix.Decks.OrderBy(c => c.Start).ToList();
        int index = sequence.IndexOf(clip);
        var neighbours = sequence.Where((_, i) => index >= 0 && Math.Abs(i - index) == 1).ToArray();
        long revision = _document.Revision;
        var side = new ComboBox
        {
            Name = "TempoSide", Width = 165,
            ItemsSource = neighbours.Select(c => sequence.IndexOf(c) < index ? "Incoming fade" : "Outgoing fade").ToArray(),
            SelectedIndex = neighbours.Length > 0 ? 0 : -1
        };
        var strategy = new ComboBox
        {
            Name = "TempoMethod", Width = 204,
            ItemsSource = new[] { "Tempo policy only", "Free fade · original 1×", "Staged tempo", "Short fade · 1 bar" },
            SelectedIndex = 0
        };
        var bridge = new Button { Content = "Find bridge…", Name = "TempoBridge" };
        var bands = new TempoBands { Name = "TempoBands", Height = 50 };
        var left = Label("", "#4AB8FF");
        var right = Label("", "#EFA75D");
        var shared = Label("", Colours.Accent);
        shared.Name = "SharedTempo";
        var chart = new Grid { ColumnDefinitions = new("205,*,212"), ColumnSpacing = 10 };
        var names = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var values = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        var aValues = Label("");
        var bValues = Label("");
        foreach (var t in new[] { left, right, aValues, bValues })
        {
            t.TextWrapping = TextWrapping.NoWrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        names.Children.Add(left);
        names.Children.Add(right);
        values.Children.Add(aValues);
        values.Children.Add(bValues);
        chart.Children.Add(names);
        Grid.SetColumn(bands, 1); chart.Children.Add(bands);
        Grid.SetColumn(values, 2); chart.Children.Add(values);
        ToolTip.SetTip(chart, "Minimum · original · maximum BPM. White marks the source tempo. Green shows shared speeds and red shows a gap.");
        var actions = Row(side, strategy, bridge);
        actions.IsVisible = chart.IsVisible = shared.IsVisible = neighbours.Length > 0;
        var explanation = Label("", Colours.Soft);
        Clip? a = null, b = null, bridgeRow = null;
        TransitionSettings? Recipe()
        {
            if (b == null || strategy.SelectedIndex <= 0) return null;
            int bars = Math.Min(4, b.Transition?.Bars ?? options.Bars);
            var form = strategy.SelectedIndex switch
            {
                1 => new TransitionSettings(bars, TransitionShape.Smooth, TransitionTempo.Original, false),
                2 => new TransitionSettings(bands.Match is { Shared: false } ? 1 : bars,
                    TransitionShape.Smooth, TransitionTempo.Staged, false),
                _ => new TransitionSettings(1, TransitionShape.Linear, TransitionTempo.Keep, false)
            };
            return form with { MixIn = b.Transition?.MixIn, MixOut = b.Transition?.MixOut };
        }
        void Advice()
        {
            bool protect = policy.IsChecked == true;
            limit.IsEnabled = !protect && !locked;
            int cap = limits[limit.SelectedIndex] ?? options.MaxTempoPercent;
            hint.Text = locked ? "Unlock the tune or transition to edit its tempo."
                : protect ? "Applying protection removes manual and automatic tempo changes. Undo restores them."
                : listed ? "These settings apply when you make the mix."
                : "Limits apply to automatic changes. Manual tempo edits stay in place.";
            if (clip.Directional is { } bounds && !protect)
                hint.Text += limits[limit.SelectedIndex] == clip.TempoLimit ? $"  Directional limits {bounds.Describe(cap)}." :
                    "  Changing this limit replaces separate limits for slowing down and speeding up.";
            if (side.SelectedIndex < 0) return;
            Clip neighbour = neighbours[side.SelectedIndex];
            (a, b) = sequence.IndexOf(neighbour) < index ? (neighbour, clip) : (clip, neighbour);
            Clip proposal = clip.Copy();
            proposal.ProtectTempo = protect;
            proposal.TempoLimit = limits[limit.SelectedIndex];
            proposal.Directional = Bounds();
            var match = TempoMatch.Between(a == clip ? proposal : a, b == clip ? proposal : b, options.MaxTempoPercent);
            bands.Update(match);
            static string Numbers(TempoBand range) => $"{range.Low:0.#}   ·   {range.Original:0.#}   ·   {range.High:0.#} BPM";
            left.Text = $"Out   {a.Title}";
            right.Text = $"In     {b.Title}";
            aValues.Text = match is { } x ? Numbers(x.Left) : $"{Bpm(a.Bpm)} BPM";
            bValues.Text = match is { } y ? Numbers(y.Right) : $"{Bpm(b.Bpm)} BPM";
            shared.Text = match is not { } m ? "No reliable tempo on both decks. Try a free or short fade."
                : (m.Shared ? $"Shared range   {m.Low:0.#} – {m.High:0.#} BPM"
                    : $"No shared tempo   ·   {m.Low - m.High:0.#} BPM gap   ·   Bridge near {m.Middle:0.#} BPM") +
                    (m.Multiplier == 1 ? "" : $"   ·   In ×{m.Multiplier:0.###}");
            shared.Foreground = Brush.Parse(match is { Shared: true } ? Colours.Accent : Colours.Warning);
            bool customTimeline = listed && _links.Entries.GetValueOrDefault(b.Id)?.First is { } linked &&
                (linked.Transition != null || linked.FadeIn?.Dj?.Locks != null);
            bool fixedPair = locked || customTimeline || (listed ? a.Locked || b.Locked || b.LockTransition ||
                _links.Entries.GetValueOrDefault(neighbour.Id)?.Locked == true :
                !Blend.CanEdit(mix, a, b) || b.FadeIn?.Dj?.Locks != null);
            int next = listed ? mix.Setlist.IndexOf(b) : mix.Setlist.FindIndex(c => c.Id == b.SourceId);
            bridgeRow = !fixedPair && next > 0 && (listed || mix.Setlist[next - 1].Id == a.SourceId)
                && !mix.Clips.Any(c => c.SourceId == mix.Setlist[next].Id && (c.Transition != null || c.LockTransition))
                ? mix.Setlist[next] : null;
            bridge.IsEnabled = bridgeRow != null;
            ToolTip.SetTip(bridge, bridge.IsEnabled ? "Close without applying and compare bridge tunes for this setlist pair."
                : "A bridge needs adjacent linked setlist entries with an unlocked automatic transition.");
            strategy.IsEnabled = !fixedPair;
            if (fixedPair && strategy.SelectedIndex > 0) strategy.SelectedIndex = 0;
            bool available = strategy.SelectedIndex <= 0 || !fixedPair && (strategy.SelectedIndex != 2 || match != null);
            apply.IsEnabled = proposed.IsEnabled = !locked && available;
            explanation.Text = customTimeline ? "Use the timeline to change this custom fade." :
                fixedPair ? "The handover is protected. Release its locks before choosing another fade." :
                strategy.SelectedIndex switch
                {
                    1 => "Both decks play at original speed during the fade.",
                    2 when match == null => "Set both beat grids before staging a tempo change.",
                    2 when match is { } range => $"Aim for {range.Left.Original * range.Speeds().Exit:0.#} → {range.Right.Original * range.Speeds().Entry:0.#} BPM, then return to base speed. Hand edits take priority.",
                    3 => "A one-bar linear fade keeps each deck at its own speed.",
                    _ => "Compare the current handover with edited limits or choose another fade."
                };
            if (available && strategy.SelectedIndex > 0)
                explanation.Text += listed ? " Apply stores the fade on the incoming row." : " Apply replaces this handover.";
        }
        void Changed()
        {
            if (limit.SelectedIndex < 0 || strategy.SelectedIndex < 0) return;
            Advice();
            if (session.Active) Hear(compare.HearingB && proposed.IsEnabled);
        }
        policy.IsCheckedChanged += (_, _) => Changed();
        limit.SelectionChanged += (_, _) => Changed();
        strategy.SelectionChanged += (_, _) => Changed();
        side.SelectionChanged += (_, _) => Changed();
        bridge.Click += (_, _) =>
        {
            if (bridgeRow == null || !Valid()) return;
            session.Stop();
            dialog.Close();
            FindBridge(bridgeRow);
        };
        Advice();
        bool Valid()
        {
            if (mix == _document.Mix && _document.Revision == revision && !_document.IsEditing) return true;
            status.Text = "The project changed. Reopen this assistant.";
            return false;
        }
        PreviewSwitch.Region? Region(bool edited)
        {
            var setting = edited ? Recipe() : null;
            Mix draft;
            Clip target;
            if (listed)
            {
                var entries = sequence.Where((_, i) => Math.Abs(i - index) <= 1).Select(c => c.Copy()).ToList();
                draft = new Mix { Setlist = entries, Gain = mix.Gain };
                if (edited) Blend.SetTempoPolicy(draft, entries.Single(c => c.Id == clip.Id),
                    policy.IsChecked == true, limits[limit.SelectedIndex], options, Bounds());
                if (setting != null) entries.Single(c => c.Id == b!.Id).Transition = setting;
                draft.Clips = AutoMix.Build(entries, _document.Options).Clips;
                target = draft.Clips.First(c => c.SourceId == (b ?? clip).Id && c.Sample is null);
                if (setting != null && target.FadeIn == null) return null;
            }
            else
            {
                draft = edited ? mix.WorkingCopy() : mix;
                if (edited) Blend.SetTempoPolicy(draft, draft.Clips[mix.Clips.IndexOf(clip)], policy.IsChecked == true,
                    limits[limit.SelectedIndex], options, Bounds());
                if (draft.Clips.FirstOrDefault(c => c.Id == (b ?? clip).Id) is not { } found) return null;
                target = found;
                if (setting != null && (draft.Clips.FirstOrDefault(c => c.Id == a!.Id) is not { } previous ||
                    Blend.Edit(draft, previous, target, setting, options) == null || draft.Clips.Count != mix.Clips.Count))
                    return null;
            }
            var (from, to) = PreviewRange(target);
            if (b == null && !listed && _cursor > clip.Start + 0.05 && MixDocument.PositionIn(clip, _cursor) is double position)
            {
                double at = MixDocument.PlaceOf(target, Math.Clamp(position, target.In, target.Out));
                from = Math.Max(0, at - 4);
                to = Math.Min(AutoMix.Duration(draft.Clips), at + 12);
            }
            else if (strategy.SelectedIndex == 2)
            {
                from = Math.Max(0, from - 8);
                to = Math.Min(AutoMix.Duration(draft.Clips), to + 8);
            }
            return new(draft, from, to, target);
        }
        PreviewSwitch.Region? Proposed()
        {
            if (Region(true) is { } draft) return draft;
            session.Stop();
            status.Text = "The fade would disturb a protected part, cue or sample. Try a shorter fade.";
            return null;
        }
        void Hear(bool useB)
        {
            if (!Valid()) return;
            var test = proposed.IsEnabled ? Proposed() : null;
            if (!useB || test != null) compare.Play(useB, Region(false), test);
        }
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
            if (!Valid()) return;
            session.Stop();
            _document.Edit(() => Blend.ResetAutomatic(mix, clip, options), "Reset automatic tempo");
            dialog.Close();
        };
        TempoBounds? Bounds() => limits[limit.SelectedIndex] == clip.TempoLimit ? clip.Directional : null;
        apply.Click += (_, _) =>
        {
            if (!apply.IsEnabled || !Valid()) return;
            session.Stop();
            var setting = Recipe();
            var prepared = setting == null ? null : Proposed();
            if (setting != null && prepared == null) return;
            bool protect = policy.IsChecked == true;
            var selected = limits[limit.SelectedIndex];
            var bounds = Bounds();
            _document.Edit(() =>
            {
                if (prepared != null && !listed) mix.Clips = prepared.Mix.Clips;
                else
                {
                    Blend.SetTempoPolicy(mix, clip, protect, selected, options, bounds);
                    if (setting != null) b!.Transition = setting;
                }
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
                Margin = new Thickness(15), Spacing = 7, Children =
                {
                    new TextBlock { Text = clip.Title, FontSize = 17, TextTrimming = TextTrimming.CharacterEllipsis },
                    info, cause,
                    Row(Label("Automatic limit"), limit, policy), hint,
                    chart, shared, actions, explanation,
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
