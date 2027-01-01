using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

internal sealed record SavedGrid(double Bpm, double FirstBeat, BeatAnchor[]? Anchors = null)
{
    internal static string Key(string hash, int song) => $"{hash}/{song}";
    internal bool IsValid => Bpm is >= Beats.MinBpm and <= Beats.MaxBpm && double.IsFinite(FirstBeat) && BeatAnchor.Valid(Anchors);
}

internal sealed partial class MainWindow
{
    private async void EditGrid(Clip clip)
    {
        if (clip.Analysis is null && !_document.IsAnalysing(clip)) _ = _document.MeasureGrid(clip);
        var dialog = PanelWindow("Beat grid", 600);
        var draft = clip.Copy();
        draft.Mute = false;
        draft.Speed = 1;
        draft.Tempo = new Curve();
        draft.Start = 0;
        draft.Loop = null;
        draft.In = 0;
        draft.Out = draft.Length;
        draft.FadeIn = draft.FadeOut = null;
        draft.Volume = new Curve();
        draft.Transition = null;
        var mix = new Mix { Clips = [draft] };
        using var session = new DraftLoop(_document);
        var wave = new TransitionWave(Colours.Tunes[0], false, hideCue: true) { Height = 68, IsHitTestVisible = false };
        double start = clip.ToTune(MixDocument.PositionIn(clip, _cursor) ?? clip.In);
        double from = Math.Clamp(start - 0.25, 0, Math.Max(0, draft.Length - 12));
        double to = Math.Min(draft.Length, from + 12);
        var confidence = new TextBlock { TextWrapping = TextWrapping.Wrap, Name = "Confidence" };
        var sections = new ComboBox { Name = "GridSections", HorizontalAlignment = HorizontalAlignment.Stretch, IsVisible = false };
        TuneSections? shown = null;
        ToolTip.SetTip(sections, "Jump to a source section. Bass, drums and lead use oscillator numbers. The metronome keeps your editable grid.");
        var bpm = new TextBox { Name = "GridTempo", Width = 104, Text = clip.Bpm?.ToString("0.#####") ?? "" };
        var phase = new TextBlock { Name = "GridPhase", VerticalAlignment = VerticalAlignment.Center };
        var remember = new CheckBox { Content = "Remember for future additions of this SID and song" };
        var click = new CheckBox { Name = "ClickTrack", Content = "Metronome", IsChecked = true };
        var listen = new Button { Content = "Loop" };
        var guides = new Button { Name = "OpenGuides", Content = "Hot cues & anchors…" };
        var detail = new TextBlock { Name = "SectionInfo", TextTrimming = TextTrimming.CharacterEllipsis };
        double point = start;
        var restore = new Button { Content = "Detected" };
        var apply = new Button { Content = "Apply", IsDefault = true, Classes = { "accent" } };
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        session.Status = text => status.Text = text;
        string? identity = null;
        bool touched = false, auto = false;
        void Paint() => wave.Show(draft, _document.Stems.Peek(TimelineView.Plain(draft)).Sound, (from, to));
        void Play() => session.Start(mix, from, to, click.IsChecked == true ? new BeatClick(draft, from, to) : null);
        void Describe()
        {
            if (shown?.At(point) is not { } part)
            {
                detail.Text = $"{draft.HotCues?.Length ?? 0} hot cues  ·  {draft.GridAnchors?.Length ?? 0} anchors";
                return;
            }
            var grid = Beats.Grid(draft, point);
            string drift = part.Drift(grid.Bpm, grid.Origin) is double d ? $"  ·  Drift {d * 1000:+0;-0;0} ms" : "";
            string repeat = part.RepeatOf is double t ? $"  ·  Repeat of {TimelineView.Clock(t, false)}" : "";
            string figure = "";
            if (draft.Analysis is { Patterns: { } patterns, Bpm: > 0 } a)
            {
                int index = (int)Math.Floor((point - a.FirstBeat) * a.Bpm.Value / 240 + 1e-6);
                figure = patterns.Part(index) switch
                {
                    DjPart.Break => "  ·  Break",
                    DjPart.Motif => "  ·  Recurring motif",
                    DjPart.Refrain => "  ·  Possible refrain",
                    _ => ""
                };
            }
            detail.Text = $"{part.Kind} {part.StructureConfidence:P0}{figure}{drift}{repeat}  ·  Energy {part.Energy:P0}";
            ToolTip.SetTip(detail, detail.Text);
        }
        sections.SelectionChanged += (_, _) =>
        {
            if (shown is null || sections.SelectedIndex <= 0) return;
            var part = shown.Items[sections.SelectedIndex - 1];
            from = part.From;
            point = from;
            Describe();
            to = Math.Min(draft.Length, part.To);
            Paint();
            if (session.Active) Play();
        };
        void Update()
        {
            bool valid = double.TryParse(bpm.Text?.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double tempo)
                && tempo is >= Beats.MinBpm and <= Beats.MaxBpm;
            listen.IsEnabled = apply.IsEnabled = valid || string.IsNullOrWhiteSpace(bpm.Text) && clip.Bpm is null;
            draft.Bpm = valid ? tempo : null;
            phase.Text = $"Origin {draft.FirstBeat:0.000} s";
            Describe();
            Paint();
            if (!apply.IsEnabled)
            {
                session.Stop();
                listen.Content = "Loop";
                status.Text = "Enter a tempo from 20 to 600 BPM.";
            }
            else if (session.Active) Play();
            else status.Text = "Preview at original speed. The click is never exported.";
        }
        void ReadAnalysis()
        {
            if (clip.Analysis is not { } found)
            {
                confidence.Text = _document.IsAnalysing(clip) ? "Measuring beat confidence…" : "Beat confidence unavailable. Set a grid manually.";
                remember.IsEnabled = restore.IsEnabled = false;
                return;
            }
            confidence.Text = $"Detected beat confidence {found.Confidence:P0}" +
                (found.Confidence < 0.60 ? "  ·  Check the beat or use a free fade." : "");
            if (found.Sections is { Items.Length: > 0 } map && !ReferenceEquals(map, shown))
            {
                shown = map;
                string Label(TuneSection part)
                {
                    string grid = part.Bpm is double tempo ? $"{tempo:0.#} BPM {part.Confidence:P0}" : "no beat";
                    string roles = part.Roles is { } v ? $"Bass {v.Bass}  Drums {v.Drums}  Lead {v.Melody}" : "No roles";
                    return $"{TimelineView.Clock(part.From, false)}  ·  {part.Kind}  ·  {(part.Stable ? "" : "? ")}{grid}  ·  {roles}";
                }
                sections.ItemsSource = map.Items.Select(Label).Prepend(
                    $"Sections {map.Items.Length}  ·  Tempo changes {map.Changes()}  ·  Uncertain {map.Items.Count(p => !p.Stable)}").ToArray();
                sections.SelectedIndex = 0;
                sections.IsVisible = true;
                draft.Analysis = found;
                Describe();
            }
            restore.IsEnabled = found.Bpm.HasValue;
            if (found.ContentId is { } hash && identity is null)
            {
                identity = SavedGrid.Key(hash, clip.Song);
                remember.IsEnabled = true;
                remember.IsChecked = _settings.Grids.ContainsKey(identity);
            }
            if (!touched && string.IsNullOrWhiteSpace(bpm.Text) && clip.Bpm.HasValue)
            {
                draft.FirstBeat = clip.FirstBeat;
                bpm.Text = clip.Bpm.Value.ToString("0.#####");
            }
        }
        var speedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var phaseRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        speedRow.Children.Add(new TextBlock { Text = "BPM", VerticalAlignment = VerticalAlignment.Center });
        speedRow.Children.Add(bpm);
        foreach (var (label, factor) in new[] { ("÷2", 0.5), ("×2", 2d) })
        {
            var button = new Button { Content = label };
            button.Click += (_, _) =>
            {
                if (draft.Bpm is double raw && raw * factor is >= Beats.MinBpm and <= Beats.MaxBpm)
                    bpm.Text = (raw * factor).ToString("0.#####");
            };
            speedRow.Children.Add(button);
        }
        speedRow.Children.Add(restore);
        foreach (int ms in new[] { -10, -1, 1, 10 })
        {
            var button = new Button { Content = $"{ms:+0;-0} ms", Padding = new Thickness(7, 4) };
            button.Click += (_, _) => { touched = true; auto = false; draft.FirstBeat += ms / 1000.0; Update(); };
            phaseRow.Children.Add(button);
        }
        phaseRow.Children.Add(phase);
        bpm.TextChanging += (_, _) =>
        {
            touched = true;
            auto = auto && bpm.Text == clip.Analysis?.Bpm?.ToString("0.#####");
            Update();
        };
        restore.Click += (_, _) =>
        {
            if (clip.Analysis is not { Bpm: double original } analysis) return;
            draft.FirstBeat = analysis.FirstBeat;
            draft.GridAnchors = null;
            touched = true;
            bpm.Text = original.ToString("0.#####");
            remember.IsChecked = false;
            auto = true;
            Update();
        };
        listen.Click += (_, _) =>
        {
            if (session.Active) session.Stop();
            else Play();
            listen.Content = session.Active ? "Stop" : "Loop";
        };
        click.IsCheckedChanged += (_, _) => { if (session.Active) Play(); };
        guides.Click += async (_, _) =>
        {
            session.Stop();
            listen.Content = "Loop";
            var before = draft.GridAnchors;
            point = await EditGuides(dialog, draft, point);
            if (!ReferenceEquals(before, draft.GridAnchors))
            {
                touched = true;
                if (draft.Bpm is null && draft.GridAnchors is [var first, ..])
                {
                    draft.FirstBeat = first.At;
                    bpm.Text = first.Bpm.ToString("0.#####");
                }
            }
            from = Math.Clamp(point, 0, Math.Max(0, draft.Length - 0.1));
            to = Math.Min(draft.Length, from + 12);
            sections.SelectedIndex = sections.ItemCount > 0 ? 0 : -1;
            Update();
        };
        apply.Click += (_, _) =>
        {
            Update();
            if (!apply.IsEnabled || !_document.Mix.Tunes.Contains(clip)) return;
            if (identity is not null && draft.Bpm is double tempo)
            {
                if (remember.IsChecked == true) _settings.Grids[identity] = new(tempo, draft.FirstBeat, draft.GridAnchors);
                else _settings.Grids.TryRemove(identity, out _);
                _factsGrown = true;
            }
            if ((clip.Md5 ?? clip.Analysis?.ContentId) is { } md5 && !(clip.HotCues ?? []).SequenceEqual(draft.HotCues ?? []))
            {
                string key = SavedGrid.Key(md5, clip.Song);
                if (draft.HotCues is { Length: > 0 } bank) _settings.HotCues[key] = bank;
                else _settings.HotCues.TryRemove(key, out _);
            }
            _settings.Save();
            bool hand = draft.GridAnchors is { Length: > 0 } || draft.Bpm.HasValue && !auto && (touched || clip.GridByHand || remember.IsChecked == true);
            _document.SetGuides(clip, touched ? draft.Bpm : clip.Bpm, draft.FirstBeat, hand, draft.GridAnchors, draft.HotCues);
            dialog.Close();
        };
        dialog.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(16), Spacing = 9,
                Children =
                {
                    new TextBlock { Text = $"{clip.Title}  ·  Song {clip.Song}", FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    confidence, sections, detail, wave, speedRow, phaseRow, remember,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { listen, click, guides } },
                    status, DialogButtons(dialog, "Cancel", apply)
                }
            }
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) => { ReadAnalysis(); Paint(); };
        ReadAnalysis();
        Update();
        timer.Start();
        try { await dialog.ShowDialog(this); }
        finally { timer.Stop(); }
    }
}
