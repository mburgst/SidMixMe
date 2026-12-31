using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private async void EditVoiceRoles(Clip? clip, double cursor, double? useSource = null)
    {
        if (clip == null || _document.IsEditing) { Say("Choose a timeline tune first."); return; }
        using var session = new DraftLoop(_document);
        var dialog = PanelWindow("Voice roles", 562);
        bool readOnly = clip.Locked || Blend.Protected(_document.Mix).Contains(clip);
        long revision = _document.Revision;
        int count = clip.OscillatorCount;
        double source = useSource ?? clip.ToTune(MixDocument.PositionIn(clip, cursor) ?? clip.In);
        VoiceMap? map = clip.RoleMap ?? VoiceMap.Detect(clip);
        string Oscillator(int voice) => voice == 0 ? "None" : count == 3 ? $"Voice {voice}" :
            $"SID {(voice - 1) / 3 + 1} · {(voice - 1) % 3 + 1}";
        string[] choices = ["Auto", "None", .. Enumerable.Range(1, count).Select(Oscillator)];
        var roles = Enum.GetValues<VoiceRole>();
        var section = new ComboBox { Name = "RoleSection", HorizontalAlignment = HorizontalAlignment.Stretch };
        var corrections = roles.Select(role => new ComboBox { Name = $"Route{role}", Width = 130, ItemsSource = choices }).ToArray();
        var estimates = roles.Select(_ => new TextBlock { VerticalAlignment = VerticalAlignment.Center }).ToArray();
        var scores = roles.Select(_ => new TextBlock { VerticalAlignment = VerticalAlignment.Center }).ToArray();
        var mute = new ComboBox { Name = "MuteRole", Width = 128, ItemsSource = roles.Select(r => r.ToString()).Prepend("Off").ToArray() };
        var solo = new ComboBox { Name = "SoloRole", Width = 128, ItemsSource = roles.Select(r => r.ToString()).Prepend("Off").ToArray() };
        var local = _settings.RememberedRoles(clip);
        bool saved = local != null && clip.RoleMap is { } current && current.Regions.SequenceEqual(local.Regions);
        var remember = new CheckBox
        {
            Name = "RememberRoles", IsEnabled = !readOnly && !string.IsNullOrEmpty(clip.Md5),
            Content = "Remember corrections for new copies of this subtune", IsChecked = saved
        };
        var restore = new Button { Content = "Use saved", IsVisible = local != null, IsEnabled = !readOnly };
        var reset = new Button { Content = "Reset section" };
        var hear = new Button { Content = "Hear section", Name = "HearRoles" };
        var apply = new Button { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 38 };
        session.Status = s => status.Text = s;

        var table = new StackPanel { Spacing = 4 };
        static TextBlock Label(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center };
        static Grid Row(params Control[] cells)
        {
            var row = new Grid { ColumnDefinitions = new("*,*,*,140") };
            for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); row.Children.Add(cells[i]); }
            return row;
        }
        table.Children.Add(Row(Label("Role"), Label("Detected"), Label("Confidence"), Label("Use in section")));
        foreach (var role in roles)
        {
            int i = (int)role;
            table.Children.Add(Row(Label(role.ToString()), estimates[i], scores[i], corrections[i]));
        }

        bool changing = false;
        int Index() => Math.Max(0, section.SelectedIndex);
        void Play()
        {
            if (map == null) return;
            var region = map.Regions[Index()];
            // Audition the original SID in isolation, regardless of timeline trims, loops or fades.
            var plain = TimelineView.Plain(clip);
            plain.Out = plain.Length;
            plain.RoleMap = map;
            session.Start(new Mix { Clips = [plain] }, region.From, region.To);
            hear.Content = "Stop";
        }
        void Show()
        {
            if (map == null) return;
            changing = true;
            var region = map.Regions[Index()];
            var part = clip.Analysis?.Sections?.At(region.From);
            var e = part?.VoiceEvidence;
            double?[] evidence = [e?.Bass, e?.Drums, e?.Melody, e?.Arpeggio];
            foreach (var role in roles)
            {
                int i = (int)role;
                estimates[i].Text = Oscillator(region.Estimate[role]);
                scores[i].Text = evidence[i] is double score && region.Estimate[role] > 0 ? $"{score:P0}" : "—";
                corrections[i].SelectedIndex = region.Changes[role] + 1;
            }
            solo.SelectedIndex = map.Solo is { } s ? (int)s + 1 : 0;
            mute.SelectedIndex = map.Mute is { } m ? (int)m + 1 : 0;
            changing = false;
            if (session.Active) Play();
            else status.Text = readOnly ? "Locked tune or transition. Listen here, then unlock before applying edits." :
                "Solo and mute follow the role throughout this tune. An absent solo role is silent.";
        }
        section.SelectionChanged += (_, _) => { if (!changing && section.SelectedIndex >= 0) Show(); };
        foreach (var role in roles)
        {
            ComboBox choice = corrections[(int)role];
            choice.SelectionChanged += (_, _) =>
            {
                if (changing || choice.SelectedIndex < 0 || map == null) return;
                map = map.Correct(Index(), role, choice.SelectedIndex - 1);
                Show();
            };
        }
        void Listen(ComboBox changed)
        {
            if (changing || map == null || changed.SelectedIndex < 0) return;
            VoiceRole? chosen = changed.SelectedIndex == 0 ? null : (VoiceRole)(changed.SelectedIndex - 1);
            map = changed == solo ? map with { Solo = chosen, Mute = chosen == map.Mute ? null : map.Mute }
                : map with { Mute = chosen, Solo = chosen == map.Solo ? null : map.Solo };
            Show();
        }
        solo.SelectionChanged += (_, _) => Listen(solo);
        mute.SelectionChanged += (_, _) => Listen(mute);
        reset.Click += (_, _) =>
        {
            if (map == null) return;
            foreach (var role in roles) map = map.Correct(Index(), role, -1);
            Show();
        };
        hear.Click += (_, _) =>
        {
            if (!session.Active) { Play(); return; }
            session.Stop();
            hear.Content = "Hear section";
            Show();
        };
        apply.Click += (_, _) =>
        {
            if (readOnly || map == null || !map.Valid(clip)) return;
            if (_document.Revision != revision || !_document.Mix.Clips.Contains(clip))
            {
                status.Text = "The project changed. Reopen Voice roles.";
                return;
            }
            session.Stop();
            _document.Edit(() => clip.UseRoles(map), "Edit voice roles");
            if (saved || remember.IsChecked == true)
            {
                _settings.RememberRoles(clip, remember.IsChecked == true ? map : null);
                _settings.Save();
            }
            dialog.Close();
        };
        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        void Ready()
        {
            map ??= VoiceMap.Detect(clip);
            bool ready = map?.Valid(clip) == true;
            section.IsEnabled = table.IsEnabled = mute.IsEnabled = solo.IsEnabled = hear.IsEnabled = reset.IsEnabled = ready;
            apply.IsEnabled = ready && !readOnly;
            if (!ready)
            {
                if (_document.IsAnalysing(clip))
                {
                    status.Text = "Measuring oscillator roles…";
                    wait.Start();
                }
                else
                {
                    wait.Stop();
                    status.Text = "No section analysis available. Check that the SID file is accessible.";
                }
                return;
            }
            wait.Stop();
            changing = true;
            section.ItemsSource = map!.Regions.Select(r =>
            {
                string kind = clip.Analysis?.Sections?.At(r.From)?.Kind.ToString() ?? "Section";
                return $"{TimelineView.Clock(r.From, false)} – {TimelineView.Clock(r.To, false)}   ·   {kind}";
            }).ToArray();
            section.SelectedIndex = map.IndexAt(source);
            changing = false;
            Show();
        }
        restore.Click += (_, _) =>
        {
            if (local == null || readOnly) return;
            if (map != null && section.SelectedIndex >= 0) source = map.Regions[Index()].From;
            map = local with { Solo = map?.Solo, Mute = map?.Mute };
            remember.IsChecked = true;
            Ready();
        };
        wait.Tick += (_, _) => Ready();
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Spacing = 9, Margin = new Thickness(14), Children =
            {
                new TextBlock { Text = clip.Title, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                section, table,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
                    { Label("Solo"), solo, Label("Mute"), mute, reset } },
                new TextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = "Hear the original section. Auto follows the detected oscillator. Changes affect automatic voice fades. Fixed voice selections stay fixed." },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { remember, restore } },
                status, DialogButtons(dialog, "Cancel", hear, apply)
            }
        }};
        if (map == null && !_document.IsAnalysing(clip)) _ = _document.MeasureGrid(clip);
        Ready();
        try { await dialog.ShowDialog(this); }
        finally { wait.Stop(); }
    }
}
