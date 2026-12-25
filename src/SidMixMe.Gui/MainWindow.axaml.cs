using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow : Window
{
    /// <summary>Hands a drag to the system. The checks take it here, for they run without one.</summary>
    internal Func<PointerPressedEventArgs, DataTransfer, Task> StartDrag = (press, data) => DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);

    private static readonly DataFormat<string> TuneFormat = DataFormat.CreateStringApplicationFormat("sidmixme-tune");
    private static readonly FilePickerFileType MixFiles = new("SidMixMe mix") { Patterns = ["*.sidmix"] };

    private readonly Settings _settings = Settings.Load();
    private readonly MixDocument _document;
    private readonly TuneBrowser _browser;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _showing, _closing;
    private int _search, _ticks;
    private double _cursor, _peak;
    private string? _rowsFor;
    private CancellationTokenSource? _export;
    private PointerPressedEventArgs? _dragStart;
    private Point _dragFrom;

    public MainWindow() : this(null) { }

    public MainWindow(string? file)
    {
        InitializeComponent();
        _document = new MixDocument(_settings);
        _browser = new TuneBrowser(_settings);
        Timeline.Document = _document;
        SnapBox.IsChecked = Timeline.SnapToBeat = _settings.Snap;

        _document.Changed += ShowState;
        _document.Failed += Say;
        _document.Player.Stopped += error => Dispatcher.UIThread.Post(() => { if (error is not null) Say(error); });
        Timeline.Hint += Say;
        Timeline.ViewChanged += ShowScroll;
        Timeline.SizeChanged += (_, _) => ShowScroll();
        Timeline.SeekRequested += Seek;
        _browser.Grown += () => Dispatcher.UIThread.Post(Search);

        WireTools();
        WireBrowser();
        WireInspector();
        WireDrops();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);

        _tick.Tick += (_, _) => Tick();
        Opened += (_, _) =>
        {
            _browser.Load();
            Search();
            ShowState();
            _tick.Start();
            Timeline.SetMode(EditMode.Move);
            Timeline.Focus();
            if (file is not null)
            {
                if (Path.GetExtension(file).Equals(".sid", StringComparison.OrdinalIgnoreCase)) _document.Add(file);
                else if (_document.Open(file)) Timeline.ZoomToFit();
            }
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _tick.Stop();
            _export?.Cancel();
            _browser.Dispose();
            _document.Dispose();
            _settings.Save();
        };
    }

    private void Say(string text) => StatusText.Text = text;

    // ---- transport and tools -----------------------------------------------------

    private void WireTools()
    {
        PlayButton.Click += (_, _) => TogglePlay();
        ToStartButton.Click += (_, _) => Seek(0);
        foreach ((RadioButton button, EditMode mode) in Modes)
            button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true) ShowEffect(mode); };
        EffectMode.IsCheckedChanged += (_, _) => { if (EffectMode.IsChecked == true) ShowEffect(_effect); };
        foreach ((RadioButton button, EditMode mode) in Effects)
            button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true) ShowEffect(mode); };
        SnapBox.IsCheckedChanged += (_, _) => _settings.Snap = Timeline.SnapToBeat = SnapBox.IsChecked == true;
        UndoButton.Click += (_, _) => _document.Undo();
        RedoButton.Click += (_, _) => _document.Redo();
        BlendAllButton.Click += (_, _) => _document.BlendAll();
        FitButton.Click += (_, _) => Timeline.ZoomToFit();
        NewButton.Click += async (_, _) => { if (await MayDiscard()) _document.New(); };
        OpenButton.Click += async (_, _) => await Open();
        SaveButton.Click += async (_, _) => await Save(false);
        ExportButton.Click += async (_, _) => await Export();
        CancelButton.Click += (_, _) => _export?.Cancel();
        WireSlider(MasterSlider, 1, value => _document.Mix.Gain = value);
        HorizontalBar.Scroll += (_, _) => Timeline.OffsetX = HorizontalBar.Value;
        VerticalBar.Scroll += (_, _) => Timeline.OffsetY = VerticalBar.Value;
    }

    private (RadioButton, EditMode)[] Modes => [(MoveMode, EditMode.Move), (VolumeMode, EditMode.Volume), (TempoMode, EditMode.Tempo), (LoopMode, EditMode.Loop)];

    private (RadioButton, EditMode)[] Effects => [(BassCurve, EditMode.Bass), (MidCurve, EditMode.Mid), (TrebleCurve, EditMode.Treble), (FilterCurve, EditMode.Filter)];

    private EditMode _effect = EditMode.Filter;

    /// <summary>Changes the mode and keeps both groups of buttons in step with it.</summary>
    private void ShowEffect(EditMode mode)
    {
        if (Timeline.Mode == mode)
            return;
        Timeline.SetMode(mode);
        if (mode >= EditMode.Bass)
        {
            _effect = mode;
            EffectMode.IsChecked = true;
        }
        foreach ((RadioButton button, EditMode effect) in Effects)
            button.IsChecked = effect == mode;
    }

    private void TogglePlay()
    {
        Player player = _document.Player;
        if (player.IsPlaying)
        {
            _cursor = player.Position;
            player.Stop();
        }
        else
        {
            if (_cursor >= player.Plan.Length - 0.05)
                _cursor = 0;
            player.Play(_cursor);
        }
    }

    private void Seek(double seconds)
    {
        _cursor = seconds;
        if (_document.Player.IsPlaying)
            _document.Player.Play(seconds);
    }

    private void Tick()
    {
        Player player = _document.Player;
        if (player.IsPlaying)
        {
            _cursor = player.Position;
            double x = Timeline.ToX(_cursor);
            // Turns the page when the playhead leaves the window.
            if (x > Timeline.Bounds.Width - 20 || x < 0)
                Timeline.OffsetX = _cursor - 40 / Timeline.Scale;
        }
        PlayheadLine.MoveTo(Timeline.ToX(_cursor));
        PlayButton.Content = player.IsPlaying ? "Stop" : "Play";
        ListenButton.Content = player.IsAuditioning ? "Stop" : "Listen";
        TimeText.Text = TimelineView.Clock(_cursor, true);
        _peak = Math.Max(player.TakePeak(), _peak * 0.85);
        PeakBar.Value = _peak;

        if (++_ticks % 8 == 0)
        {
            ClipSound[] sounds = [.. _document.Mix.Clips.Select(_document.Stems.Peek)];
            if (sounds.Any(s => s.Error is null && s.Sound is not { IsLive: false }))
                Timeline.InvalidateVisual();
        }
        if (_ticks % 15 == 0)
            RefreshFacts();
        if (_ticks % 60 == 0 && _browser.IsBusy)
            Search();
    }

    private void ShowScroll()
    {
        double width = Timeline.Bounds.Width / Timeline.Scale;
        double length = _document.Mix.Clips.Select(MixPlan.EndOf).DefaultIfEmpty(0).Max() + width / 2;
        HorizontalBar.Maximum = Math.Max(Timeline.OffsetX, length - width);
        HorizontalBar.ViewportSize = width;
        HorizontalBar.LargeChange = width * 0.8;
        HorizontalBar.Value = Timeline.OffsetX;
        VerticalBar.Maximum = Math.Max(Timeline.OffsetY, Timeline.ContentHeight - Timeline.Bounds.Height);
        VerticalBar.ViewportSize = Timeline.Bounds.Height;
        VerticalBar.LargeChange = Timeline.Bounds.Height * 0.8;
        VerticalBar.Value = Timeline.OffsetY;
        PlayheadLine.MoveTo(Timeline.ToX(_cursor));
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (control)
        {
            switch (e.Key)
            {
                case Key.S: e.Handled = true; await Save(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); return;
                case Key.O: e.Handled = true; await Open(); return;
                case Key.E: e.Handled = true; await Export(); return;
                case Key.F: e.Handled = true; SearchBox.Focus(); SearchBox.SelectAll(); return;
            }
        }
        // The rest are plain keys, which a text field needs for itself.
        if (FocusManager?.GetFocusedElement() is TextBox)
            return;
        Clip? clip = _document.Selected;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Z when control && e.KeyModifiers.HasFlag(KeyModifiers.Shift): _document.Redo(); break;
            case Key.Z when control: _document.Undo(); break;
            case Key.Y when control: _document.Redo(); break;
            case Key.D when control && clip is not null: _document.Duplicate(clip); break;
            case Key.Space: TogglePlay(); break;
            case Key.Home: Seek(0); break;
            case Key.Delete or Key.Back when clip is not null: _document.Remove(clip); break;
            case Key.F: Timeline.ZoomToFit(); break;
            case Key.X when clip is not null: _document.BlendIn(clip); break;
            case Key.P when clip is not null: Hear(clip); break;
            case Key.K when clip is not null: _document.MatchKey(clip); break;
            case Key.C when clip is not null: _document.ToggleCue(clip, _cursor, Timeline.SnapToBeat); break;
            case Key.B when clip is not null: _document.SetBar(clip, _cursor, !e.KeyModifiers.HasFlag(KeyModifiers.Shift)); break;
            case Key.T when clip is not null: Tap(clip); break;
            case Key.OemComma: JumpToCue(-1); break;
            case Key.OemPeriod: JumpToCue(1); break;
            case Key.Left or Key.Right when clip is not null && Timeline.IsFocused:
                _document.Nudge(clip, e.Key == Key.Left ? -1 : 1, fine: e.KeyModifiers.HasFlag(KeyModifiers.Alt)); break;
            case Key.D1: MoveMode.IsChecked = true; break;
            case Key.D2: VolumeMode.IsChecked = true; break;
            case Key.D3: TempoMode.IsChecked = true; break;
            case Key.D4: LoopMode.IsChecked = true; break;
            case Key.D5: ShowEffect(EditMode.Bass); break;
            case Key.D6: ShowEffect(EditMode.Mid); break;
            case Key.D7: ShowEffect(EditMode.Treble); break;
            case Key.D8: ShowEffect(EditMode.Filter); break;
            case Key.Add or Key.OemPlus: Timeline.Zoom(1.25, Timeline.Bounds.Width / 2); break;
            case Key.Subtract or Key.OemMinus: Timeline.Zoom(0.8, Timeline.Bounds.Width / 2); break;
            default: e.Handled = false; break;
        }
    }

    // ---- browser -------------------------------------------------------------------

    private void WireBrowser()
    {
        _typing.Tick += (_, _) => { _typing.Stop(); Search(); };
        SearchBox.TextChanged += (_, _) => { _typing.Stop(); _typing.Start(); };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || TuneList.ItemCount == 0) return;
            TuneList.SelectedIndex = Math.Max(0, TuneList.SelectedIndex);
            TuneList.ContainerFromIndex(TuneList.SelectedIndex)?.Focus();
            e.Handled = true;
        };
        TuneList.DoubleTapped += (_, _) => AddMarked();
        TuneList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Listen();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        FittingBox.IsChecked = _settings.FittingFirst;
        FittingBox.IsCheckedChanged += (_, _) => { _settings.FittingFirst = FittingBox.IsChecked == true; Search(); };
        _document.Facts.Found += _ => _factsGrown = true;
        ListenButton.Click += (_, _) => Listen();
        AddButton.Click += (_, _) => AddMarked();
        HvscButton.Click += async (_, _) =>
        {
            if (await PickFolder("Folder of the High Voltage SID Collection") is not { } folder) return;
            // The folder above the collection is an easy mistake.
            if (!Directory.Exists(Path.Combine(folder, "DOCUMENTS")) && Directory.Exists(Path.Combine(folder, "C64Music")))
                folder = Path.Combine(folder, "C64Music");
            if (!File.Exists(Path.Combine(folder, "DOCUMENTS", "Songlengths.md5")))
            {
                Say("That folder is no HVSC: DOCUMENTS/Songlengths.md5 is missing.");
                return;
            }
            _settings.HvscFolder = folder;
            Reload();
        };
        AddFolderButton.Click += async (_, _) =>
        {
            if (await PickFolder("Folder with SID tunes") is not { } folder || _settings.Folders.Contains(folder)) return;
            _settings.Folders.Add(folder);
            Reload();
        };
        ShowFolders();
    }

    private void Reload()
    {
        _settings.Save();
        ShowFolders();
        _browser.Load();
        Search();
    }

    private void ShowFolders()
    {
        FolderList.Children.Clear();
        foreach (string folder in _settings.Folders)
        {
            var remove = new Button { Content = "Remove", Padding = new Thickness(6, 2) };
            remove.Click += (_, _) => { _settings.Folders.Remove(folder); Reload(); };
            DockPanel.SetDock(remove, Dock.Right);
            FolderList.Children.Add(new DockPanel { Children = { remove, new TextBlock { Text = folder, TextTrimming = TextTrimming.PrefixCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } } });
        }
    }

    private async void Search()
    {
        int turn = ++_search;
        string query = SearchBox.Text ?? "";
        try
        {
            (List<TuneItem> items, string status) = await Task.Run(() => _browser.Find(query));
            if (turn != _search || _closing)
                return;
            SearchStatus.Text = status;
            // Not for the list nobody has asked for, which is the whole collection.
            _analysed = query.Trim().Length > 0 ? [.. items.Take(MaxAnalysed).Select(i => i.File)] : [];
            _document.Facts.Want(_analysed);
            _firstShown = null;
            ShowFacts(items);
            if (_settings.FittingFirst)
                items = [.. items.OrderBy(i => i.Rank)];
            // The same hits again, while the index grows, must not take the mark away.
            if (TuneList.ItemsSource is List<TuneItem> old && old.SequenceEqual(items))
                ShowFacts(old);
            else
            {
                string? marked = (TuneList.SelectedItem as TuneItem)?.File;
                TuneList.ItemsSource = items;
                TuneList.SelectedItem = items.FirstOrDefault(i => i.File == marked);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SearchStatus.Text = e.Message;
        }
    }

    private const int MaxAnalysed = 200;
    private volatile bool _factsGrown;
    private string? _fitsFor, _firstShown;
    private IReadOnlyList<string> _analysed = [];

    /// <summary>Tempo and key beside each hit, and whether it goes with the mix as it is.</summary>
    private void ShowFacts(IEnumerable<TuneItem> items)
    {
        Clip? beside = _document.Selected ?? _document.Mix.Clips.MaxBy(MixPlan.EndOf);
        double? bpm = beside?.Bpm * beside?.Speed * beside?.Tempo.At(beside.Out);
        string? key = beside is null ? null : MusicKey.OfClip(beside);
        _fitsFor = $"{bpm:F1} {key}";
        foreach (TuneItem item in items)
            item.Show(_document.Facts.Get(item.File), bpm, key);
    }

    /// <summary>Twice a second, when something is new.</summary>
    private void RefreshFacts()
    {
        if (TuneList.ItemsSource is not List<TuneItem> items)
            return;
        // The rows on the screen come before the others.
        string[] shown = [.. TuneList.GetRealizedContainers().Select(c => c.DataContext).OfType<TuneItem>().Select(i => i.File)];
        if (_analysed.Count > 0 && shown.Length > 0 && shown[0] != _firstShown)
        {
            _firstShown = shown[0];
            _document.Facts.Want([.. shown.Concat(_analysed).Distinct()]);
        }
        string? before = _fitsFor;
        bool grown = _factsGrown;
        _factsGrown = false;
        ShowFacts(items);
        if (_settings.FittingFirst && (grown || before != _fitsFor) && !items.Zip(items.Skip(1)).All(p => p.First.Rank <= p.Second.Rank))
            Search();
    }

    private void AddMarked()
    {
        if (TuneList.SelectedItem is TuneItem tune)
            AddTune(tune.File, null, null);
    }

    private void AddTune(string file, double? start, int? lane)
    {
        bool first = _document.Mix.Clips.Count == 0;
        _document.Add(file, start, lane);
        if (first) Timeline.ZoomToFit();
        else ShowScroll();
    }

    private void Listen()
    {
        if (_document.Player.IsAuditioning) _document.Player.Stop();
        else if (TuneList.SelectedItem is TuneItem tune) _document.Audition(tune.File);
    }

    // ---- dragging in ------------------------------------------------------------------

    private void WireDrops()
    {
        TuneList.AddHandler(PointerPressedEvent, (_, e) => (_dragStart, _dragFrom) = (e, e.GetPosition(this)), RoutingStrategies.Tunnel);
        TuneList.AddHandler(PointerReleasedEvent, (_, _) => _dragStart = null, RoutingStrategies.Tunnel);
        TuneList.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (_dragStart is not { } start || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;
            Point moved = e.GetPosition(this) - _dragFrom;
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 8 || (start.Source as Control)?.DataContext is not TuneItem tune)
                return;
            _dragStart = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(TuneFormat, tune.File));
            await StartDrag(start, data);
            Timeline.ShowDrop(null);
        }, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            Point at = e.GetPosition(Timeline);
            bool over = new Rect(Timeline.Bounds.Size).Contains(at);
            bool takes = e.DataTransfer.Contains(DataFormat.File) || over && e.DataTransfer.Contains(TuneFormat);
            e.DragEffects = takes ? DragDropEffects.Copy : DragDropEffects.None;
            Timeline.ShowDrop(takes && over ? at : null);
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => Timeline.ShowDrop(null));
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            Point at = e.GetPosition(Timeline);
            bool over = new Rect(Timeline.Bounds.Size).Contains(at);
            Timeline.ShowDrop(null);
            (double start, int lane) = Timeline.DropPlace(at);
            if (e.DataTransfer.TryGetValue(TuneFormat) is { } tune)
            {
                if (over) AddTune(tune, start, lane);
                return;
            }
            string[] files = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()];
            if (files.FirstOrDefault(f => f.EndsWith(".sidmix", StringComparison.OrdinalIgnoreCase)) is { } mix)
            {
                if (await MayDiscard() && _document.Open(mix)) Timeline.ZoomToFit();
                return;
            }
            foreach (string file in files)
            {
                if (Directory.Exists(file))
                {
                    if (!_settings.Folders.Contains(file)) _settings.Folders.Add(file);
                    Reload();
                }
                else
                {
                    AddTune(file, over ? start : null, over ? lane : null);
                    over = false;   // the first goes where it was dropped, the others behind it
                }
            }
        });
    }

    // ---- the selected tune -----------------------------------------------------------------

    /// <summary>One drag of a slider is one step to undo; a double-click goes back to normal.</summary>
    private void WireSlider(Slider slider, double normal, Action<double> set)
    {
        slider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _document.Begin();
            if (e.ClickCount != 2) return;
            slider.Value = normal;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        slider.AddHandler(PointerReleasedEvent, (_, _) => _document.End(), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        slider.AddHandler(PointerCaptureLostEvent, (_, _) => _document.End(), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        slider.ValueChanged += (_, e) =>
        {
            if (_showing) return;
            set(e.NewValue);
            _document.Touch();
        };
    }

    private void WireInspector()
    {
        void OnClip(Action<Clip> change) { if (!_showing && _document.Selected is { } clip) change(clip); }
        WireSlider(GainSlider, 1, value => OnClip(c => c.Gain = value));
        WireSlider(SpeedSlider, 1, value => OnClip(c => c.Speed = Math.Abs(value - 1) < 0.002 ? 1 : value));
        WireSlider(PitchSlider, 0, value => OnClip(c => c.Semitones = Math.Round(value)));
        WireSlider(BassSlider, 1, value => OnClip(c => c.Bass.Gain = Centred(value, 1)));
        WireSlider(MidSlider, 1, value => OnClip(c => c.Mid.Gain = Centred(value, 1)));
        WireSlider(TrebleSlider, 1, value => OnClip(c => c.Treble.Gain = Centred(value, 1)));
        WireSlider(FilterSlider, 0, value => OnClip(c => c.Filter = Centred(value, 0)));
        KeepPitchBox.IsCheckedChanged += (_, _) => OnClip(c => _document.Edit(() => c.KeepPitch = KeepPitchBox.IsChecked == true));
        BarsBox.ItemsSource = BarChoices.Select(n => $"{n} bars").ToArray();
        BarsBox.SelectedIndex = Math.Max(0, Array.IndexOf(BarChoices, _settings.BlendBars));
        BarsBox.SelectionChanged += (_, _) => { if (BarsBox.SelectedIndex >= 0) _settings.BlendBars = BarChoices[BarsBox.SelectedIndex]; };
        SwapBassBox.IsChecked = _settings.SwapBass;
        SwapBassBox.IsCheckedChanged += (_, _) => _settings.SwapBass = SwapBassBox.IsChecked == true;
        OwnTempoBox.IsChecked = _settings.OwnTempoAfter;
        OwnTempoBox.IsCheckedChanged += (_, _) => _settings.OwnTempoAfter = OwnTempoBox.IsChecked == true;
        BlendButton.Click += (_, _) => OnClip(_document.BlendIn);
        HearButton.Click += (_, _) => OnClip(Hear);
        MatchKeyButton.Click += (_, _) => OnClip(_document.MatchKey);
        CueButton.Click += (_, _) => OnClip(c => _document.ToggleCue(c, _cursor, Timeline.SnapToBeat));
        BarButton.Click += (_, _) => OnClip(c => _document.SetBar(c, _cursor, snap: true));
        TapButton.Click += (_, _) => OnClip(Tap);
        _tapped.Tick += (_, _) => TakeTaps();
        MatchButton.Click += (_, _) => OnClip(_document.MatchLeader);
        HalfButton.Click += (_, _) => OnClip(c => _document.Edit(() => c.Bpm /= 2));
        DoubleButton.Click += (_, _) => OnClip(c => _document.Edit(() => c.Bpm *= 2));
        DuplicateButton.Click += (_, _) => OnClip(_document.Duplicate);
        RemoveButton.Click += (_, _) => OnClip(_document.Remove);
        SongBox.ValueChanged += (_, _) => OnClip(c =>
        {
            if (SongBox.Value is { } song && (int)song != c.Song) _document.ChangeSong(c, (int)song);
        });
    }

    private static readonly int[] BarChoices = [2, 4, 8, 16, 32];

    /// <summary>Plays the way into a tune, from a few seconds before.</summary>
    private void Hear(Clip clip)
    {
        double from = clip.FadeIn is { } fade ? MixDocument.PlaceOf(clip, fade.From) : clip.Start;
        _cursor = Math.Max(0, from - 4);
        _document.Player.Play(_cursor);
    }

    private void JumpToCue(int direction)
    {
        IEnumerable<double> cues = _document.Mix.Clips.SelectMany(c => c.Cues.Where(q => q >= c.In && q <= c.Out).Select(q => MixDocument.PlaceOf(c, q)));
        // While playing, going back must get past the cue just heard.
        double here = _cursor, slack = _document.Player.IsPlaying ? 0.7 : 0.01;
        double[] there = [.. cues.Where(c => direction > 0 ? c > here + 0.01 : c < here - slack).Order()];
        if (there.Length > 0)
            Seek(direction > 0 ? there[0] : there[^1]);
        else
            Say(direction > 0 ? "No cue further on." : "No cue before this.");
    }

    // ---- tapping the beat -------------------------------------------------------------------

    private readonly List<double> _taps = [];
    private readonly DispatcherTimer _tapped = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private string? _tapFor;

    private void Tap(Clip clip)
    {
        if (!_document.Player.IsPlaying || MixDocument.PositionIn(clip, _document.Player.Position) is not double at)
        {
            Say($"Play \"{clip.Title}\" and tap along with its beat.");
            return;
        }
        if (_tapFor != clip.Id)
            _taps.Clear();
        _tapFor = clip.Id;
        _taps.Add(clip.ToTune(at));
        _tapped.Stop();
        _tapped.Start();
        Say(MixDocument.FromTaps(_taps) is { } found ? $"{_taps.Count} taps: {found.Bpm:F1} BPM" : $"{_taps.Count} taps…");
    }

    /// <summary>When the tapping has stopped, it is one edit.</summary>
    private void TakeTaps()
    {
        _tapped.Stop();
        if (_document.Mix.Clips.FirstOrDefault(c => c.Id == _tapFor) is { } clip && MixDocument.FromTaps(_taps) is { } found)
        {
            _document.Edit(() => (clip.Bpm, clip.FirstBeat) = (found.Bpm, found.FirstBeat));
            Say($"{clip.Title}: {found.Bpm:F1} BPM from {_taps.Count} taps.");
        }
        _taps.Clear();
    }

    /// <summary>The middle of a knob is easy to hit.</summary>
    private static double Centred(double value, double middle) => Math.Abs(value - middle) < 0.02 ? middle : value;

    private static string Decibels(double gain) => gain == 1 ? "original" : gain < 0.003 ? "out" : $"{20 * Math.Log10(gain):+0.0;-0.0} dB";

    private void ShowState()
    {
        _showing = true;
        try
        {
            Title = $"{(_document.FilePath is { } path ? Path.GetFileNameWithoutExtension(path) : "New mix")}{(_document.IsModified ? " *" : "")} - SidMixMe";
            UndoButton.IsEnabled = _document.CanUndo;
            RedoButton.IsEnabled = _document.CanRedo;
            MasterSlider.Value = _document.Mix.Gain;
            Clip? clip = _document.Selected;
            Inspector.IsVisible = clip is not null;
            NothingSelected.IsVisible = clip is null;
            if (clip is not null)
                ShowClip(clip);
        }
        finally
        {
            _showing = false;
        }
        ShowScroll();
    }

    private void ShowClip(Clip clip)
    {
        ClipTitle.Text = clip.Title;
        ClipFacts.Text = string.Join("  ·  ", new[]
        {
            clip.Author, TimelineView.Clock(clip.Length, false),
            clip.Bpm is double found ? $"{found:F1} BPM" : _document.IsAnalysing(clip) ? "looking for the beat…" : "no steady beat found", KeyBeside(clip) ?? (clip.Key is { } key ? $"key {key}" : null)
        }.Where(s => !string.IsNullOrEmpty(s)));
        ToolTip.SetTip(ClipTitle, clip.File);
        GainSlider.Value = clip.Gain;
        GainText.Text = $"{clip.Gain:P0}";
        SpeedSlider.Value = clip.Speed;
        SpeedText.Text = clip.Bpm is double bpm ? $"{bpm * clip.Speed:F1} BPM" : $"{clip.Speed:P1}";
        PitchSlider.Value = clip.Semitones;
        PitchText.Text = clip.Semitones == 0 ? "original" : $"{clip.Semitones:+0.##;-0.##} st";
        (BassSlider.Value, MidSlider.Value, TrebleSlider.Value, FilterSlider.Value) = (clip.Bass.Gain, clip.Mid.Gain, clip.Treble.Gain, clip.Filter);
        (BassText.Text, MidText.Text, TrebleText.Text) = (Decibels(clip.Bass.Gain), Decibels(clip.Mid.Gain), Decibels(clip.Treble.Gain));
        FilterText.Text = TimelineView.FilterText(clip.Filter);
        KeepPitchBox.IsChecked = clip.KeepPitch;
        MatchButton.IsEnabled = clip.Bpm is not null && _document.Leader(clip) is not null;
        Clip? before = _document.Previous(clip);
        BlendButton.IsEnabled = before is not null;
        MatchKeyButton.IsEnabled = before is not null && clip.Key is not null && before.Key is not null;
        BarButton.IsEnabled = clip.Bpm is not null;
        HalfButton.IsEnabled = DoubleButton.IsEnabled = clip.Bpm is not null;

        if (_rowsFor != clip.Id + clip.Tracks.Count)
        {
            _rowsFor = clip.Id + clip.Tracks.Count;
            int songs = 1;
            try { songs = SidFile.Parse(StemService.ReadSid(clip.File)).Songs; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
            SongBox.Maximum = songs;
            SongCount.Text = $"of {songs}";
            VoiceRows.Children.Clear();
            for (int i = 0; i < clip.Tracks.Count; i++)
                VoiceRows.Children.Add(VoiceRow(i, clip.Tracks.Count > Mixing.Clip.TracksPerChip));
        }
        SongBox.Value = clip.Song;
        for (int i = 0; i < clip.Tracks.Count; i++)
            ((Slider)((Grid)VoiceRows.Children[i]).Children[1]).Value = clip.Tracks[i].Gain;
    }

    /// <summary>How the key as heard goes with the tune before.</summary>
    private string? KeyBeside(Clip clip) =>
        _document.Previous(clip) is { } before && MusicKey.OfClip(before) is { } a && MusicKey.OfClip(clip) is { } b
            ? $"{b} {(MusicKey.Fits(a, b) ? "fits" : "clashes with")} {a}" : null;

    private Grid VoiceRow(int track, bool severalChips)
    {
        string name = track % 4 == 3 ? "Samples" : $"Voice {track % 4 + 1}";
        var slider = new Slider { Maximum = 1.5, [Grid.ColumnProperty] = 1 };
        WireSlider(slider, 1, value => { if (_document.Selected is { } clip && track < clip.Tracks.Count) clip.Tracks[track].Gain = value; });
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("88,*,92"), ColumnSpacing = 8,
            Children = { new TextBlock { Text = severalChips ? $"{track / 4 + 1}: {name}" : name, VerticalAlignment = VerticalAlignment.Center }, slider }
        };
    }

    // ---- files --------------------------------------------------------------------------------

    private async Task<string?> PickFolder(string title)
    {
        IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    private async Task Open()
    {
        if (!await MayDiscard())
            return;
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open a mix", FileTypeFilter = [MixFiles] });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path && _document.Open(path))
            Timeline.ZoomToFit();
    }

    private async Task<bool> Save(bool elsewhere)
    {
        string? path = _document.FilePath;
        if (path is null || elsewhere)
        {
            IStorageFile? picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the mix", DefaultExtension = "sidmix", FileTypeChoices = [MixFiles], SuggestedFileName = Path.GetFileNameWithoutExtension(path) ?? "mix"
            });
            path = picked?.TryGetLocalPath();
        }
        if (path is null || !_document.Save(path))
            return false;
        Say($"Saved: {path}");
        return true;
    }

    private static readonly (string Ending, FilePickerFileType Type)[] ExportFiles =
    [
        (".wav", new FilePickerFileType("WAV") { Patterns = ["*.wav"] }),
        (".flac", new FilePickerFileType("FLAC, lossless and smaller") { Patterns = ["*.flac"] }),
        (".mp3", new FilePickerFileType("MP3, 320 kbit/s") { Patterns = ["*.mp3"] })
    ];

    /// <summary>A name with a known ending says the format itself; any other gets the one of the chosen format.</summary>
    internal static string ExportPath(string path, FilePickerFileType? type) =>
        ExportFiles.Any(f => path.EndsWith(f.Ending, StringComparison.OrdinalIgnoreCase)) ? path
            : path + (ExportFiles.FirstOrDefault(f => f.Type.Name == type?.Name).Ending ?? ".wav");

    private async Task Export()
    {
        if (_export is not null || _document.Mix.Clips.Count == 0)
        {
            Say(_export is null ? "The mix is empty." : "An export is running.");
            return;
        }
        SaveFilePickerResult picked = await StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
        {
            // Windows puts the ending of the chosen format on by itself; elsewhere ExportPath does.
            Title = "Export the mix", DefaultExtension = OperatingSystem.IsWindows() ? "wav" : null, FileTypeChoices = [.. ExportFiles.Select(f => f.Type)],
            SuggestedFileName = Path.GetFileNameWithoutExtension(_document.FilePath) ?? "mix"
        });
        if (picked.File?.TryGetLocalPath() is not { } chosen)
            return;
        string path = ExportPath(chosen, picked.SelectedFileType);
        if (path != chosen && File.Exists(path))
        {
            // The dialog has only asked about the name without the ending.
            Say($"{Path.GetFileName(path)} exists already. Export again and choose that file to replace it.");
            return;
        }

        _export = new CancellationTokenSource();
        WorkBar.IsVisible = CancelButton.IsVisible = true;
        try
        {
            // A copy: the mix may be edited while it is written.
            await MixExport.ToFile(Mix.FromJson(_document.Mix.ToJson()), _document.Stems, path,
                (what, done) => Dispatcher.UIThread.Post(() => { if (_export is not null) { Say($"{what}…"); WorkBar.Value = done; } }), _export.Token);
            Say($"Exported: {path}");
        }
        catch (OperationCanceledException)
        {
            Say("Export cancelled.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Say($"Export failed: {e.Message}");
        }
        finally
        {
            _export.Dispose();
            _export = null;
            WorkBar.IsVisible = CancelButton.IsVisible = false;
        }
    }

    /// <summary>Asks about unsaved changes; true when the mix may go.</summary>
    private async Task<bool> MayDiscard()
    {
        if (!_document.IsModified)
            return true;
        var dialog = new Window
        {
            Title = "SidMixMe", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Button Choice(string text, bool? answer)
        {
            var button = new Button { Content = text };
            button.Click += (_, _) => dialog.Close(answer);
            return button;
        }
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children =
            {
                new TextBlock { Text = "The mix has changes that are not saved." },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Choice("Save", true), Choice("Discard", false), Choice("Cancel", null) } }
            }
        };
        bool? answer = await dialog.ShowDialog<bool?>(this);
        return answer switch { true => await Save(false), false => true, null => false };
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing || !_document.IsModified)
        {
            _closing = true;
            return;
        }
        e.Cancel = true;
        if (await MayDiscard())
        {
            _closing = true;
            Close();
        }
    }
}
