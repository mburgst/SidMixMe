using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Audition a private timeline. Only Apply enters the document's undo history.</summary>
internal sealed partial class TransitionWindow : Window
{
    private readonly MixDocument _document;
    private readonly DraftLoop _session;
    private readonly CheckBox _balance = new() { Content = "Match level", Name = "MatchPreviewLevel" };
    private readonly CheckBox _alternate = new() { Content = "A/B", Name = "AutoCompare" };
    private readonly ComboBox _interval = Interval("CompareInterval");
    private readonly TransitionInfo _pair;
    private readonly Mix _original;
    private readonly int _fromIndex, _toIndex;
    private readonly string _snapshot;
    private readonly BlendOptions _defaults;
    private readonly TransitionWave _upper, _lower;
    private readonly TextBlock _outTitle = Label(""), _inTitle = Label("");
    private readonly TextBlock _summary = Label(""), _notice = Label(""), _length = Label(""), _times = Label("");
    private readonly ComboBox _presets = Choice("TransitionPreset"), _shape = Choice("TransitionShape"), _tempo = Choice("TransitionTempo");
    private readonly Slider _bars = new()
    {
        Name = "TransitionBars", Minimum = 1, Maximum = 32, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 4
    };
    private readonly CheckBox _bass = new() { Name = "TransitionBass", Content = "Bass swap" };
    private readonly Button _play = new() { Content = "Loop" }, _a = new() { Content = "A · Original" }, _b = new() { Content = "B · Edited" };
    private readonly Button _apply = new() { Content = "Apply", Classes = { "accent" }, IsEnabled = false };
    private readonly TextBox _name = new() { Name = "PresetName", PlaceholderText = "New preset name", MaxLength = TransitionPresetStore.NameLength };
    private readonly TranslateTransform _position = new();
    private readonly Border _head;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private List<TransitionPreset> _library = [.. TransitionPreset.BuiltIn];
    private TransitionSettings? _choice;
    private Mix? _draft;
    private string? _description;
    private bool _sync, _compare, _playing;
    private (double From, double To) _range;

    public event Action<string>? Applied;

    private static TextBlock Label(string text) => new()
    {
        Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };
    private static ComboBox Choice(string name) => new() { Name = name, HorizontalAlignment = HorizontalAlignment.Stretch };
    internal static ComboBox Interval(string name) => new()
    {
        Name = name, Width = 99, ItemsSource = new[] { "2 bars", "4 bars", "8 bars", "16 bars", "32 bars" }, SelectedIndex = 2
    };
    internal static string ShapeName(TransitionShape shape) => shape switch
    {
        TransitionShape.EchoOut => "Echo Out",
        TransitionShape.HardCut => "Hard Cut",
        _ => shape.ToString()
    };

    private static Mix Copy(Mix mix) => new() { Gain = mix.Gain, Options = mix.Options, Clips = [.. mix.Clips.Select(c => c.Copy())] };

    public TransitionWindow(MixDocument document, TransitionInfo pair, Size available)
    {
        _session = new DraftLoop(document);
        _session.Status = text =>
        {
            if (!_playing || _session.Active || text.Length == 0) return;
            ShowStopped();
            Notice(text, true);
        };
        (_document, _pair, _snapshot, _defaults) = (document, pair, document.Snapshot, document.Options.Blend);
        _original = Copy(document.Mix);
        _fromIndex = document.Mix.Clips.IndexOf(pair.From);
        _toIndex = document.Mix.Clips.IndexOf(pair.To);
        Title = "Edit transition - SidMixMe";
        Width = Math.Min(790, available.Width - 32);
        MaxHeight = available.Height - 32;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var first = Colours.OfClip(document.Mix, pair.From);
        var second = Colours.OfClip(document.Mix, pair.To);
        _outTitle.Foreground = first.Title;
        _inTitle.Foreground = second.Title;
        double height = available.Height < 550 ? 36 : 58;
        _upper = new TransitionWave(first, false) { Height = height, Name = "OutgoingWave" };
        _lower = new TransitionWave(second, true) { Height = height, Name = "IncomingWave" };
        _head = new Border { Background = Brushes.White, Width = 1, HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false, IsHitTestVisible = false, RenderTransform = _position };
        _shape.ItemsSource = Enum.GetValues<TransitionShape>().Select(ShapeName).ToArray();
        _tempo.ItemsSource = new[] { "Beat match", "Keep speeds", "Original 1×", "Staged" };
        _summary.FontWeight = FontWeight.SemiBold;
        _times.Foreground = Brush.Parse(Colours.Soft);
        _notice.FontSize = 12;
        _length.Width = 58;
        _length.HorizontalAlignment = HorizontalAlignment.Right;
        ToolTip.SetTip(_bars, "Requested bars. A short tune or a tempo limit may require a shorter overlap.");
        ToolTip.SetTip(_tempo, "Match beats, keep speeds, use original speed, or move towards the closest allowed tempos on either side of the fade.");
        ToolTip.SetTip(_shape, "Mixer brings the new tune up first. Smooth uses equal power. Echo Out adds three beat-spaced repeats.");
        ToolTip.SetTip(_play, "Repeat this transition with four seconds either side. Space toggles playback.");
        ToolTip.SetTip(_a, "Hear the transition as it was when this editor opened.");
        ToolTip.SetTip(_b, "Hear the edited version. Adjusting a control also switches to B.");

        var save = new Button { Content = "Save preset" };
        var cancel = new Button { Content = "Cancel" };
        var settings = new StackPanel
        {
            Spacing = 6, Margin = new Thickness(0, 0, 14, 0),
            Children =
            {
                Points(),
                Row("Auto,1.3*,Auto,1.7*,Auto", Label("Preset"), _presets, Label("Length"), _bars, _length),
                Row("Auto,1*,Auto,1*,Auto", Label("Crossfade"), _shape, Label("Tempo"), _tempo, _bass),
                VoiceControls(),
                Row("1.2*,Auto,1.4*", _name, save, _notice)
            }
        };
        var waves = new Grid
        {
            Children =
            {
                new StackPanel { Spacing = 3, Children = { _outTitle, _upper, _inTitle, _lower } },
                _head
            }
        };
        var header = new StackPanel
        {
            Spacing = 6, Children = { waves, Row("Auto,Auto,*,Auto", _regions, _correction, _summary, _times) }
        };
        var scroll = new ScrollViewer
        {
            Content = settings, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, [Grid.RowProperty] = 1
        };
        ToolTip.SetTip(_alternate, "Alternate automatically on a downbeat when both grids are available.");
        ToolTip.SetTip(_balance, "Match preview levels after rendering. The exported gain is unchanged.");
        var actions = Row("Auto,Auto,Auto,Auto,Auto,Auto,*,Auto,Auto", _play, _a, _b, _balance, _alternate, _interval, new Border(), _apply, cancel);
        actions.ColumnSpacing = 7;
        Grid.SetRow(actions, 2);
        Content = new Grid
        {
            Margin = new Thickness(16, 12), RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 10,
            MaxHeight = available.Height - 60, Children = { header, scroll, actions }
        };

        try { _library = TransitionPresetStore.Load(); }
        catch (Exception e) when (PresetError(e)) { Notice(e.Message, true); }
        _choice = pair.To.Transition;
        ShowSettings(_choice);
        ShowTimes();
        _b.IsEnabled = false;
        _presets.SelectionChanged += (_, _) =>
        {
            if (_sync || _presets.SelectedIndex < 0) return;
            int index = _presets.SelectedIndex;
            Change(index == 0 ? null : _library[index - 1].Settings with { MixIn = _choice?.MixIn, MixOut = _choice?.MixOut }, index);
        };
        _shape.SelectionChanged += (_, _) => ReadSettings();
        _tempo.SelectionChanged += (_, _) => ReadSettings();
        _bars.ValueChanged += (_, _) => ReadSettings();
        _bass.IsCheckedChanged += (_, _) => ReadSettings();
        save.Click += (_, _) => SavePreset();
        _a.Click += (_, _) => ShowVersion(original: true);
        _b.Click += (_, _) => ShowVersion(original: false);
        _balance.IsCheckedChanged += (_, _) => ShowVersion(_compare);
        _alternate.IsCheckedChanged += (_, _) => ShowVersion(_compare);
        _interval.SelectionChanged += (_, _) => { if (_interval.SelectedIndex >= 0) ShowVersion(_compare); };
        WireConflicts();
        _play.Click += (_, _) => Toggle();
        cancel.Click += (_, _) => Close();
        _apply.Click += (_, _) => Apply();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            if (e.Key is Key.A or Key.B && e.KeyModifiers == KeyModifiers.None &&
                FocusManager?.GetFocusedElement() is not TextBox && !_mixIn.IsKeyboardFocusWithin &&
                !_mixOut.IsKeyboardFocusWithin && (e.Key == Key.A || _draft is not null))
            {
                ShowVersion(e.Key == Key.A);
                e.Handled = true;
            }
            if (e.Key == Key.Space && !_name.IsFocused && !_mixIn.IsKeyboardFocusWithin && !_mixOut.IsKeyboardFocusWithin
                && FocusManager?.GetFocusedElement() is not (Button or CheckBox or ComboBox))
            {
                e.Handled = true;
                Toggle();
            }
        };
        Opened += (_, _) => _play.Focus();
        _timer.Tick += (_, _) =>
        {
            _head.IsVisible = _document.Monitor.IsLooping;
            if (_playing && _draft is not null && _alternate.IsChecked == true && _session.HeardMix is { } heard &&
                Active != heard && (heard == _original || heard == _draft))
                ShowVersion(heard == _original, true);
            if (_head.IsVisible && _range.To > _range.From)
                _position.X = Math.Clamp((_document.Monitor.Position - _range.From) / (_range.To - _range.From), 0, 1) * _upper.Bounds.Width;
        };
        _document.Changed += RefreshAudio;
        _document.Monitor.Stopped += Stopped;
        Closed += (_, _) =>
        {
            _document.Changed -= RefreshAudio;
            _document.Monitor.Stopped -= Stopped;
            if (_playing) Stop();
            _session.Dispose();
        };
        ShowVersion(original: true);
    }

    private static Grid Row(string definitions, params Control[] children)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(definitions), ColumnSpacing = 10 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetColumn(children[i], i);
            row.Children.Add(children[i]);
        }
        return row;
    }

    private static bool PresetError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException;

    private void Notice(string text, bool error = false)
    {
        _notice.Text = text;
        _notice.Foreground = Brush.Parse(error ? Colours.Warning : Colours.Soft);
        ToolTip.SetTip(_notice, text);
    }

    private void SavePreset()
    {
        try
        {
            // Absolute mix points belong to this pair, never to the template.
            _library = TransitionPresetStore.Save(_name.Text ?? "", Current with { MixIn = null, MixOut = null });
            _name.Text = "";
            ShowSettings(Current, _library.Count);
            Notice($"Saved {_library[^1].Name}");
        }
        catch (Exception e) when (PresetError(e)) { Notice(e.Message, true); }
    }

    private TransitionSettings Current => _choice ?? _pair.To.FadeIn?.Automatic ?? new TransitionSettings(
        _defaults.Bars, TransitionShape.Mixer, TransitionTempo.Match, _defaults.SwapBass);

    private void ShowSettings(TransitionSettings? choice, int? selected = null)
    {
        _sync = true;
        var settings = choice ?? Current;
        if (_presets.ItemCount != _library.Count + 1)
        {
            _presets.ItemsSource = _library.Select(p => p.Name).Prepend("Project defaults").ToArray();
            _presets.PlaceholderText = "Custom";
        }
        int index = _library.FindIndex(p => p.Settings == settings with { MixIn = null, MixOut = null });
        _presets.SelectedIndex = selected ?? (choice is null ? 0 : index < 0 ? -1 : index + 1);
        _shape.SelectedIndex = (int)settings.Shape;
        bool cut = settings.Shape == TransitionShape.HardCut;
        _tempo.SelectedIndex = (int)settings.Tempo;
        _bass.IsChecked = settings.SwapBass;
        _bars.Value = settings.Bars;
        _length.Text = cut ? "Cut" : settings.Bars == 1 ? "1 bar" : $"{settings.Bars} bars";
        _bars.IsEnabled = _tempo.IsEnabled = _bass.IsEnabled = !cut;
        ShowPoints(settings, cut);
        _sync = false;
    }

    private void ReadSettings()
    {
        if (_sync || _shape.SelectedIndex < 0 || _tempo.SelectedIndex < 0) return;
        var shape = (TransitionShape)_shape.SelectedIndex;
        Change(shape == TransitionShape.HardCut
            ? new TransitionSettings(1, shape, TransitionTempo.Keep, false, Current.MixOut, Current.MixIn)
            : Current with { Bars = (int)Math.Round(_bars.Value), Shape = shape, Tempo = (TransitionTempo)_tempo.SelectedIndex, SwapBass = _bass.IsChecked == true });
    }

    private void Change(TransitionSettings? settings, int? selected = null)
    {
        _choice = settings;
        ShowSettings(settings, selected);
        // Replay each edit from A, so changing a control never accumulates trims or glides.
        Mix draft = Copy(_original);
        _description = Blend.Edit(draft, draft.Clips[_fromIndex], draft.Clips[_toIndex], settings, _defaults);
        _draft = _description is null ? null : draft;
        ShowTimes();
        _apply.IsEnabled = _b.IsEnabled = _draft is not null;
        ShowVersion(original: _draft is null);
        if (_draft is null)
        {
            _summary.Text = "No room. Try Suggest, reset the points or shorten the fade.";
            _summary.Foreground = Brush.Parse(Colours.Warning);
            ToolTip.SetTip(_summary, _summary.Text);
        }
    }

    private Mix Active => _compare || _draft is null ? _original : _draft;

    private void ShowVersion(bool original, bool following = false)
    {
        _compare = original;
        _a.Classes.Set("accent", original);
        _b.Classes.Set("accent", !original);
        Clip incoming = Active.Clips[_toIndex];
        _range = MainWindow.PreviewRange(incoming);
        _times.Text = $"{TimelineView.Clock(_range.From, true)} – {TimelineView.Clock(_range.To, true)}";
        _play.IsEnabled = _range.To - _range.From >= 0.05;
        if (!_play.IsEnabled && _playing) Stop();
        _summary.Text = original ? _pair.Reason ?? "Original transition" : _description;
        _summary.Foreground = Brush.Parse((original ? _pair.HasIssue : incoming.FadeIn?.Timed is { Cause: not FadeCause.ByChoice })
            ? Colours.Warning : Colours.Text);
        ToolTip.SetTip(_summary, _summary.Text);
        ShowConflicts();
        RefreshAudio();
        _alternate.IsEnabled = _draft is not null && ComparePoint.For(_original.Clips[_toIndex]).BeatFrames > 0 &&
            ComparePoint.For(_draft.Clips[_toIndex]).BeatFrames > 0;
        if (_playing && !following) Listen();
    }

    private void Listen()
    {
        DraftLoop.Partner? partner = null;
        var (from, to) = _range;
        if (_regions.SelectedIndex > 0)
        {
            var span = _spans[_regions.SelectedIndex - 1];
            from = Math.Max(from, span.From - 1);
            to = Math.Min(to, span.To + 1);
        }
        else if (_draft is not null && _alternate.IsEnabled && _alternate.IsChecked == true)
        {
            var other = _compare ? _draft : _original;
            var incoming = other.Clips[_toIndex];
            var range = MainWindow.PreviewRange(incoming);
            partner = new(other, range.From, range.To, incoming, 2 << _interval.SelectedIndex);
        }
        _session.Compare(Active, from, to, Active.Clips[_toIndex], _balance.IsChecked == true, partner);
    }

    private void RefreshAudio()
    {
        Mix mix = Active;
        void Lane(TransitionWave wave, TextBlock label, Clip clip, string direction)
        {
            ClipSound sound = _document.Stems.Peek(clip);
            var original = sound.IsExact ? _document.Stems.Inspect(TimelineView.Plain(clip)).Sound : sound.Sound;
            wave.Show(clip, original, _range);
            string bpm = clip.Bpm is double tempo ? $"{tempo:0.#} BPM" : "No beat";
            string state = sound.IsFinal && sound.Error is null ? "" : $"   ·   {MainWindow.RenderLabel(sound)}";
            label.Text = $"{direction}    {clip.Title}    ·    {bpm}{state}";
            ToolTip.SetTip(label, label.Text);
        }
        Lane(_upper, _outTitle, mix.Clips[_fromIndex], "OUT");
        Lane(_lower, _inTitle, mix.Clips[_toIndex], "IN");
    }

    private void Toggle()
    {
        if (_playing) { Stop(); return; }
        if (!_play.IsEnabled) return;
        _playing = true;
        _play.Content = "Stop";
        _timer.Start();
        RefreshAudio();
        Listen();
    }

    private void Stopped(string? error) => Dispatcher.UIThread.Post(() =>
    {
        if (!_playing || _document.Monitor.IsLooping || (_session.Active && !_session.Ready)) return;
        Stop();
        if (error is not null) Notice(error, true);
    });

    private void ShowStopped()
    {
        _playing = false;
        _timer.Stop();
        _head.IsVisible = false;
        _play.Content = "Loop";
    }

    private void Stop()
    {
        ShowStopped();
        _session.Stop();
    }

    private void Apply()
    {
        if (_draft is null) return;
        if (_snapshot != _document.Snapshot || !Blend.CanEdit(_document.Mix, _pair.From, _pair.To))
        {
            Notice("Project changed. Reopen this transition.", true);
            return;
        }
        if (_playing) Stop();
        string? done = null;
        _document.Edit(() => done = Blend.Edit(_document.Mix, _pair.From, _pair.To, _choice, _defaults));
        if (done is null) { Notice("This transition cannot be applied.", true); return; }
        Applied?.Invoke(done);
        Close();
    }
}
