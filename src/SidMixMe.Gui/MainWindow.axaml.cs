using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Mixing;
using SidMixMe.Sid;
using Track = SidMixMe.Mixing.Track;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow : Window
{
    /// <summary>Hands a drag to the system. The checks take it here, for they run without one.</summary>
    internal Func<PointerPressedEventArgs, DataTransfer, Task> StartDrag = (press, data) => DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);

    private static readonly DataFormat<string> TuneFormat = DataFormat.CreateStringApplicationFormat("sidmixme-tune");
    private static readonly FilePickerFileType MixFiles = new("SidMixMe mix") { Patterns = ["*.sidmix"] };

    private static readonly FilePickerFileType PackageFiles = new("Project with its tunes, 7z") { Patterns = ["*.7z"] };
    private static readonly FilePickerFileType OpenFiles = new("Mixes and projects") { Patterns = ["*.sidmix", "*.7z"] };

    private readonly Settings _settings;
    private readonly MixDocument _document;
    private readonly TuneBrowser _browser;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _showing, _closing, _byMouse;
    private int _search, _ticks;
    private double _cursor, _peak;
    private string? _rowsFor;
    private CancellationTokenSource? _export;
    private (PointerPressedEventArgs Press, Point At, object? Item, string[] Selected, TuneItem[] Tunes)? _dragStart;
    private TuneItem[]? _draggedTunes;

    public MainWindow() : this(null) { }

    public MainWindow(string? file, Settings? settings = null)
    {
        _settings = settings ?? Settings.Load();
        InitializeComponent();
        _document = new MixDocument(_settings);
        _browser = new TuneBrowser(_settings);
        Timeline.Document = _document;
        SnapBox.IsChecked = Timeline.SnapToBeat = _settings.Snap;

        _document.Changed += ShowState;
        _document.Failed += Say;
        _document.Player.Stopped += error => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && !_document.Monitor.IsAuditioning) _document.Stems.Audition(null);
            if (error is not null) Say(error);
        });
        Timeline.Hint += Say;
        Timeline.ViewChanged += ShowScroll;
        Timeline.SizeChanged += (_, _) => ShowScroll();
        Timeline.SeekRequested += Seek;
        Timeline.MenuRequested += ShowMenu;
        Timeline.PreviewHighlight += LoopSelection;
        Timeline.EditHighlight += ShowHighlights;
        _browser.Grown += () => Dispatcher.UIThread.Post(() => Search(false, _restoreBrowser ? _settings.BrowserPage : _page));

        WireTools();
        WireProjects();
        WireAudio();
        HookRanges();
        WireBrowser();
        WireSetlist();
        WireInspector();
        WireWorkspace();
        WireDrops();
        SizeChanged += (_, e) => ArrangeWorkspace(e.NewSize);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        // After a click on a button the keys go on working on the timeline. Whoever goes from button to button with Tab stays there.
        AddHandler(PointerPressedEvent, (_, _) => _byMouse = true, RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, (_, _) => { if (_byMouse) Timeline.Focus(); }, handledEventsToo: true);

        _tick.Tick += (_, _) => Tick();
        Opened += async (_, _) =>
        {
            // The window answers although other programs, or our own renderings, keep the computer busy.
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            Dispatcher.UIThread.Post(() =>
            {
                if (_closing) return;
                _browser.Load();
                Search(false, _restoreBrowser ? _settings.BrowserPage : 0);
                if (_settings.BackgroundScan is { Valid: true } scan)
                    _document.Facts.Scanner.Start(scan);
            }, DispatcherPriority.Background);
            ShowState();
            _tick.Start();
            Timeline.SetMode(EditMode.Move);
            Timeline.Focus();
            Dispatcher.UIThread.Post(() => { _laidOut = true; ShowState(); }, DispatcherPriority.ApplicationIdle);
            if (file is not null)
            {
                if (Path.GetExtension(file).Equals(".sid", StringComparison.OrdinalIgnoreCase)) AddToSetlist(file, null);
                else await OpenProject(file);
            }
            else await OfferRecovery();
            OfferExports();
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _tick.Stop();
            _typing.Stop();
            _tapped.Stop();
            _autosave.Stop();
            ClearRecovery();
            _export?.Cancel();
            _audioQueue?.Dispose();
            _activeQuery?.Cancel();
            if (!_restoreBrowser)
            {
                _settings.BrowserPage = _page;
                _settings.BrowserFile = (TuneList.SelectedItem as TuneItem)?.File;
                _settings.BrowserSong = (TuneList.SelectedItem as TuneItem)?.Song ?? 0;
            }
            _browser.Dispose();
            _document.Dispose();
            _settings.Save();
        };
    }

    private void Say(string text)
    {
        StatusText.Text = text;
        ToolTip.SetTip(StatusText, text);
    }

    private void ShowProject()
    {
        _cursor = 0;
        Timeline.OffsetY = 0;
        Timeline.ZoomToFit();
        Timeline.Focus();
    }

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
        UndoButton.ContextRequested += (_, e) => { e.Handled = true; ShowHistory(); };
        RedoButton.ContextRequested += (_, e) => { e.Handled = true; ShowHistory(); };
        BlendAllButton.Click += (_, _) => _document.BlendAll();
        FitButton.Click += (_, _) => Timeline.ZoomToFit();
        NewButton.Click += async (_, _) => await New();
        HelpButton.Click += (_, _) => _ = new HelpWindow(ClientSize).ShowDialog(this);
        HelpButton.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(HelpButton).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            ShowCommands();
        };
        OpenButton.Click += async (_, _) => await Open();
        SaveButton.Click += async (_, _) => await Save(false);
        ExportButton.Click += async (_, _) =>
        {
            if (_audioQueue?.Active == true) ShowQueue();
            else await Export();
        };
        ExportButton.ContextRequested += (_, e) => { ShowQueue(); e.Handled = true; };
        CancelButton.Click += (_, _) => _export?.Cancel();
        WireSlider(MasterSlider, 1, value => _document.Mix.Gain = value);
        RangeButton.Click += (_, _) => ShowRanges();
        Navigator.ScrollTo += seconds => Timeline.OffsetX = seconds;
        Navigator.RequestScan += MeasureNavigator;
        Navigator.RequestAudioReview += GuidedAudioCheck;
        Navigator.LoopIssue += LoopMeasuredIssue;
        Navigator.JumpTo += seconds => { Seek(seconds); Timeline.Focus(); };
        Navigator.Chosen += clip =>
        {
            _document.Select(clip);
            Timeline.Reveal(clip);
            Timeline.Focus();
        };
        VerticalBar.Scroll += (_, _) => Timeline.OffsetY = VerticalBar.Value;
    }

    private (RadioButton, EditMode)[] Modes => [(MoveMode, EditMode.Move), (VolumeMode, EditMode.Volume), (TempoMode, EditMode.Tempo), (LoopMode, EditMode.Loop)];

    private (RadioButton, EditMode)[] Effects => [(BassCurve, EditMode.Bass), (MidCurve, EditMode.Mid), (TrebleCurve, EditMode.Treble), (FilterCurve, EditMode.Filter)];

    private EditMode _effect = EditMode.Filter;

    /// <summary>Changes the mode and keeps both groups of buttons in step with it.</summary>
    private void ShowEffect(EditMode mode)
    {
        if (_compact) ShowSection(mode >= EditMode.Bass ? 1 : 0);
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
        if (player.IsAuditioning)
        {
            player.Stop();
            return;
        }
        if (_document.Mix.Clips.Count == 0)
        {
            Say(_document.Mix.Setlist.Count == 0 ? "Start by adding tunes to the setlist." : "Press Make the mix to turn your setlist into a timeline.");
            return;
        }
        if (player.IsPlaying)
        {
            _cursor = player.Position;
            player.Stop();
        }
        else
        {
            if (_cursor >= player.Plan.Length - 0.05)
                _cursor = 0;
            PlayAt(_cursor);
            ShowCursor();
        }
    }

    /// <summary>Scrolls to the playhead when it is out of view.</summary>
    private void ShowCursor()
    {
        double x = Timeline.ToX(_cursor);
        if (!Timeline.IsDragging && (x < 0 || x > Timeline.Bounds.Width - 20))
            Timeline.OffsetX = _cursor - 40 / Timeline.Scale;
    }

    private void Seek(double seconds)
    {
        _cursor = seconds;
        ShowCursor();
        if (_document.Player.IsPlaying)
            PlayAt(seconds);
        else Prioritize();
    }

    private void Tick()
    {
        Player player = _document.Player;
        if (player.IsPlaying)
        {
            // Turns the page when the playhead leaves the window, but not for someone who has scrolled away from it.
            bool inView = Timeline.ToX(_cursor) is double x && x >= 0 && x <= Timeline.Bounds.Width - 20;
            _cursor = player.Position;
            if (inView)
                ShowCursor();
        }
        Timeline.Playhead = _cursor;
        Navigator.MoveTo(_cursor);
        PlayheadLine.MoveTo(Timeline.ToX(_cursor));
        PlayButton.Content = player.IsPlaying || player.IsAuditioning ? "Stop" : "Play";
        ListenButton.Content = Monitoring ? "Stop" : "Listen";
        TimeText.Text = TimelineView.Clock(_cursor, true);
        _peak = Math.Max(player.TakePeak(), _peak * 0.85);
        PeakBar.Value = _peak;

        if (++_ticks % 3 == 0)
            LiveTempo.Text = player.IsAuditioning ? "Preview" : player.Plan.BpmAt(_cursor) is double tempo ? $"{tempo:F1} BPM" : "— BPM";
        if (_ticks % 8 == 0)
        {
            if (player.IsPlaying) Prioritize();
            ShowRenderStatus();
        }
        if (_ticks % 15 == 0)
        {
            RefreshScan();
            RefreshFacts();
        }
        if (_ticks % 60 == 0 && _browser.IsBusy)
            Search(false, _page);
    }

    private void ShowScroll()
    {
        double width = Timeline.Bounds.Width / Timeline.Scale;
        Navigator.View(Timeline.OffsetX, width);
        VerticalBar.Maximum = Math.Max(0, Timeline.ContentHeight - Timeline.Bounds.Height);
        if (Timeline.OffsetY > VerticalBar.Maximum)
            Timeline.OffsetY = VerticalBar.Maximum;
        VerticalBar.ViewportSize = Timeline.Bounds.Height;
        VerticalBar.LargeChange = Timeline.Bounds.Height * 0.8;
        VerticalBar.Value = Timeline.OffsetY;
        PlayheadLine.MoveTo(Timeline.ToX(_cursor));
        Prioritize();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        _byMouse = false;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        bool browsing = SearchBox.IsKeyboardFocusWithin || TuneList.IsKeyboardFocusWithin;
        Action? always = e.Key switch
        {
            Key.K when control && !shift && !alt => ShowCommands,
            Key.U when control && shift && !alt => () => EditVoiceRoles(_document.Selected, _cursor),
            Key.V when control && shift && !alt => ShowVariants,
            Key.R when control && shift && !alt => () => RecordMoves(_document.Selected, _cursor),
            Key.S when control && !alt => () => _ = Save(shift),
            Key.O when control && shift && !alt => ShowRecent,
            Key.O when control && !alt => () => _ = Open(),
            Key.T when control && shift && !alt => ShowTempoOverview,
            Key.T when control && !alt => ShowTransitions,
            Key.H when control && !alt => ShowHistory,
            Key.I when control && !alt => () => _ = PickSids(),
            Key.E when control && shift && !alt => ShowQueue,
            Key.E when control && !alt => () => _ = Export(),
            Key.N when control && !alt => () => _ = New(),
            Key.F when control && shift && !alt => () => Collections(TuneList.SelectedItem as TuneItem),
            Key.F when control && !alt && SetlistBox.IsKeyboardFocusWithin => FindListed,
            Key.B when control && shift && !alt => BrowseBatch,
            Key.A when control && !shift && !alt && TuneList.IsKeyboardFocusWithin => TuneList.Selection.SelectAll,
            Key.F when control && !alt => () => { SearchBox.Focus(); SearchBox.SelectAll(); },
            >= Key.F5 and <= Key.F10 when control && shift && !alt => () => FavouriteShortcut(e.Key - Key.F5),
            Key.F6 when !control && !shift && !alt => ShowWorkspace,
            Key.F1 => () => _ = new HelpWindow(ClientSize).ShowDialog(this),
            Key.Enter when control && browsing => () => AddMarked(straight: shift),
            Key.M when control && shift && !alt => ShowRanges,
            Key.L when control && !alt => LoopRange,
            Key.OemComma when control && !alt => () => JumpMarker(-1),
            Key.OemPeriod when control && !alt => () => JumpMarker(1),
            Key.M when control && alt && !shift => () => _ = MakeMix(quick: true),
            Key.M when control && !alt => () => _ = MakeMix(),
            Key.Escape when Timeline.CancelDrag() => () => Say("Put back."),
            Key.Escape when !Timeline.IsFocused => () => Timeline.Focus(),
            _ => null
        };
        // The rest are plain keys, which a text field needs for itself.
        Action? act = always ?? (SetlistBox.IsKeyboardFocusWithin ? SetlistAction(e.Key, control, alt, shift) : null) ?? (FocusManager?.GetFocusedElement() is TextBox ? null : ActionOf(e.Key, control, shift, alt));
        if (act is null)
            return;
        e.Handled = true;
        act();
    }

    /// <summary>What a key does outside of text fields.</summary>
    private Action? ActionOf(Key key, bool control, bool shift, bool alt)
    {
        Clip? clip = _document.Selected;
        bool snap = Timeline.SnapToBeat, onTimeline = Timeline.IsFocused;
        if (control)
            return key switch
            {
                Key.Z when shift => _document.Redo,
                Key.A when shift && clip is not null => ShowPatterns(clip, _cursor),
                Key.A when onTimeline && !shift && !alt => () => _document.SelectMany(_document.Mix.Clips, clip),
                >= Key.D1 and <= Key.D8 when alt && clip is not null => () => JumpHotCue(clip, key - Key.D1),
                Key.Z => _document.Undo,
                Key.Y => _document.Redo,
                Key.D when clip is not null => () => _document.Duplicate(clip),
                Key.Left or Key.Right when onTimeline => () => StepPlayhead(key == Key.Left ? -1 : 1, shift ? 4 : 1),
                Key.Up or Key.Down when onTimeline && clip is not null => () =>
                {
                    _document.Translate(clip, 0, key == Key.Up ? -1 : 1);
                    Timeline.Reveal(clip);
                },
                _ => null
            };
        if (alt)
            return key switch
            {
                >= Key.D1 and <= Key.D8 when clip is not null => () => SwitchVoice(clip, key - Key.D1, shift),
                Key.Left or Key.Right when onTimeline && clip is not null => () => _document.Nudge(clip, key == Key.Left ? -1 : 1, fine: true),
                Key.Up or Key.Down when onTimeline && clip is not null && Timeline.Mode == EditMode.Loop => () => Say(Timeline.ChangeLoop(clip, key == Key.Up ? 1 : -1, 0)),
                Key.Delete or Key.Back when onTimeline && clip is not null && Timeline.Mode == EditMode.Loop => () => Say(Timeline.ChangeLoop(clip, 0, null)),
                Key.Up or Key.Down when onTimeline && clip is not null => () => BendCurve(clip, key == Key.Up ? 1 : -1),
                Key.Delete or Key.Back when onTimeline && clip is not null => () => BendCurve(clip, 0),
                _ => null
            };
        return key switch
        {
            Key.Space => TogglePlay,
            Key.Home => () => Seek(0),
            Key.End => () => Seek(_document.Mix.Clips.Select(MixPlan.EndOf).DefaultIfEmpty(0).Max()),
            Key.Delete or Key.Back when shift && onTimeline && clip is not null => () => _document.RemoveSelection(clip, true),
            Key.Escape when onTimeline && _document.SelectionCount > 1 => () => _document.Select(clip),
            // In the list of tunes it would look as if it took a tune out of there.
            Key.Delete or Key.Back when clip is not null && !TuneList.IsKeyboardFocusWithin && !SetlistBox.IsKeyboardFocusWithin => () => _document.Remove(clip),
            Key.F => Timeline.ZoomToFit,
            Key.G => () => SnapBox.IsChecked = SnapBox.IsChecked != true,
            Key.X when clip is not null => () => _document.BlendIn(clip),
            Key.P when clip is not null && shift => () => HearLoop(clip),
            Key.P when clip is not null => () => Hear(clip),
            Key.H when clip is not null => () => _document.MatchLeader(clip),
            Key.R when shift && AllTemposButton.IsEnabled => () => ResetProjectTempo(false),
            Key.R when !shift && clip is not null => () => _document.ResetTempo(clip),
            Key.K when clip is not null => () => _document.MatchKey(clip),
            Key.C when clip is not null => () => _document.ToggleCue(clip, _cursor, snap),
            Key.B when clip is not null => () => _document.SetBar(clip, _cursor, !shift),
            Key.T when clip is not null => () => Tap(clip),
            Key.I or Key.O when clip is not null => () => _document.Trim(clip, _cursor, key == Key.I, snap),
            Key.D when clip is not null => () => _document.Split(clip, _cursor, snap),
            Key.L when shift && clip is not null => () => LoopAssistant(clip, _cursor),
            Key.L when clip is not null => () => _document.ToggleLoop(clip, _cursor, snap, Timeline.Voice),
            Key.V when clip is not null => () => Say(Timeline.ChooseVoice(clip, shift ? -1 : 1)),
            Key.E when clip is not null => () => ShowSound(clip),
            Key.M when clip is not null => () => _document.EditControl(clip, () => clip.Mute = !clip.Mute, "Mute tune"),
            Key.S when clip is not null => () => _document.EditControl(clip, () => clip.Solo = !clip.Solo, "Solo tune"),
            Key.OemComma => () => JumpToCue(-1),
            Key.OemPeriod => () => JumpToCue(1),
            Key.Left or Key.Right when shift && onTimeline && clip is not null && Timeline.Mode == EditMode.Loop => () => Say(Timeline.ChangeLoop(clip, 0, key == Key.Left ? -1 : 1)),
            Key.Left or Key.Right when onTimeline && clip is not null => () => _document.Nudge(clip, key == Key.Left ? -1 : 1, fine: false),
            Key.Left or Key.Right when onTimeline => () => StepPlayhead(key == Key.Left ? -1 : 1, 1),
            Key.Up or Key.Down when onTimeline => () => Choose(key == Key.Up ? -1 : 1),
            Key.PageUp or Key.PageDown when onTimeline => () => Timeline.OffsetX += (key == Key.PageUp ? -0.8 : 0.8) * Timeline.Bounds.Width / Timeline.Scale,
            Key.D1 => () => MoveMode.IsChecked = true,
            Key.D2 => () => VolumeMode.IsChecked = true,
            Key.D3 => () => TempoMode.IsChecked = true,
            Key.D4 => () => LoopMode.IsChecked = true,
            Key.D5 => () => ShowEffect(EditMode.Bass),
            Key.D6 => () => ShowEffect(EditMode.Mid),
            Key.D7 => () => ShowEffect(EditMode.Treble),
            Key.D8 => () => ShowEffect(EditMode.Filter),
            Key.Add or Key.OemPlus => () => Timeline.Zoom(1.25, Timeline.Bounds.Width / 2),
            Key.Subtract or Key.OemMinus => () => Timeline.Zoom(0.8, Timeline.Bounds.Width / 2),
            _ => null
        };
    }

    /// <summary>The next tune of the mix, or the one before, in the order they are heard.</summary>
    private void Choose(int direction)
    {
        Clip[] clips = [.. _document.Mix.Clips.OrderBy(c => c.Start)];
        if (clips.Length == 0)
            return;
        int now = Array.IndexOf(clips, _document.Selected);
        Clip next = clips[now < 0 ? 0 : Math.Clamp(now + direction, 0, clips.Length - 1)];
        _document.Select(next);
        Timeline.Reveal(next);
    }

    private void StepPlayhead(int direction, int beats)
    {
        Clip? clip = _document.Selected ?? _document.Mix.Clips.FirstOrDefault(c => MixDocument.PositionIn(c, _cursor) is not null);
        double beat = clip?.Bpm is double bpm ? 60 / bpm / new TimeMap(clip.Speed, clip.Tempo).TempoAt(MixDocument.PositionIn(clip, _cursor) ?? clip.In) : 0.5;
        Seek(Math.Max(0, _cursor + direction * beats * beat));
    }

    private void SwitchVoice(Clip clip, int voice, bool solo)
    {
        if (voice >= clip.Tracks.Count)
            return;
        Track track = clip.Tracks[voice];
        _document.EditControl(clip, () => { if (solo) track.Solo = !track.Solo; else track.Mute = !track.Mute; }, solo ? "Solo voice" : "Mute voice");
    }

    /// <summary>Raises or lowers the curve shown at the playhead by a step; 0 takes the point there away.</summary>
    private void BendCurve(Clip clip, int direction)
    {
        if (Timeline.Mode == EditMode.Move)
            Say("Choose a curve first: 2 volume, 3 tempo, 5 to 8 bass, mid, treble and filter.");
        else if (MixDocument.PositionIn(clip, _cursor) is not double at)
            Say("The playhead is not inside the chosen tune.");
        else
            Say(Timeline.BendCurve(clip, at, direction));
    }

    /// <summary>What can be done with a tune, where the pointer is.</summary>
    private void ShowMenu(Clip? clip, double at)
    {
        var menu = new ContextMenu();
        // Keep the entire first level within a small desktop work area.
        ItemsControl Group(string title)
        {
            var group = new MenuItem { Header = title };
            menu.Items.Add(group);
            return group;
        }
        void Item(string text, Action act, string? key = null, bool on = true, ItemsControl? group = null)
        {
            var item = new MenuItem { Header = text, IsEnabled = on, InputGesture = key is null ? null : KeyGesture.Parse(key) };
            item.Click += (_, _) => act();
            (group ?? menu).Items.Add(item);
        }
        bool snap = Timeline.SnapToBeat;
        Item("Play from here", () => { _document.Player.Stop(); _cursor = at; TogglePlay(); });
        if (clip is not null && _document.SelectedBlock(clip) is { } block)
        {
            bool allLocked = _document.Selection.All(c => c.Locked);
            Item($"Duplicate {block.Count} tunes", () => _document.Duplicate(clip), "Ctrl+D");
            Item(allLocked ? "Unlock selection" : "Lock selection", () => _document.LockSelection(!allLocked));
            Item("Remove selection", () => _document.Remove(clip), "Delete", !block.Protected);
            Item("Remove and close gap", () => _document.RemoveSelection(clip, true), "Shift+Delete",
                !block.Protected && block.Contiguous(_document.Mix));
            Item("Select only this tune", () => _document.Select(clip), "Escape");
        }
        else if (clip is not null)
        {
            Clip? before = _document.Previous(clip);
            if (clip.Sample == null) Item("Must Play…", () => ShowHighlights(clip));
            if (clip.SourceId is { } source && _document.Mix.Setlist.Find(c => c.Id == source) is { } linked)
                Item("Replace tune…", () => FindBridge(linked, replace: true, timeline: true));
            Item(clip.Locked ? "Unlock tune" : "Lock tune", () => _document.Edit(() => clip.Locked = !clip.Locked));
            if (clip.Sample != null) Item("Edit DJ sample…", () => EditDjSample(clip));
            if (clip.Sample is { HostVoice: > 0 } insert)
                Item(insert.Layer ? $"Duck original V{insert.HostVoice}" : $"Layer over original V{insert.HostVoice}",
                    () => _document.Edit(() => clip.Sample = insert with { Layer = !insert.Layer }, "Change sample layering"));
            else if (clip.Sample is null)
                Item(clip.LockTransition ? "Unlock transition" : "Lock transition", () => _document.Edit(() => clip.LockTransition = !clip.LockTransition), null, before is not null || clip.LockTransition);
            Item(clip.Mute ? "Mute off" : "Mute", () => _document.EditControl(clip, () => clip.Mute = !clip.Mute, "Mute tune"), "M");
            Item(clip.Solo ? "Solo off" : "Solo", () => _document.EditControl(clip, () => clip.Solo = !clip.Solo, "Solo tune"), "S");
            menu.Items.Add(new Separator());
            var edit = Group("Trim, loop and cues");
            Item("Cut off what is before", () => _document.Trim(clip, at, true, snap), "I", group: edit);
            Item("Cut off what is behind", () => _document.Trim(clip, at, false, snap), "O", group: edit);
            Item("Divide here", () => _document.Split(clip, at, snap), "D", group: edit);
            Item("Loop assistant…", () => LoopAssistant(clip, at), "Shift+L", group: edit);
            Item("Save voice to library…", () => CaptureSample(clip, at), group: edit);
            Item("Remove and close gap", () => _document.RemoveSelection(clip, true), "Shift+Delete",
                !Blend.Protected(_document.Mix).Contains(clip), edit);
            Item(clip.Loop is null ? "Loop 4 bars from here" : "Remove the loop", () => _document.ToggleLoop(clip, at, snap), "L", group: edit);
            Item("Cue here, or remove it", () => _document.ToggleCue(clip, at, snap), "C", group: edit);
            Item("A bar begins here", () => _document.SetBar(clip, at, snap), "B", clip.Bpm is not null, edit);
            Item("Automation patterns…", ShowPatterns(clip, at), "Ctrl+Shift+A");
            Item("Voice roles…", () => EditVoiceRoles(clip, at), "Ctrl+Shift+U", group: edit);
            Item("Record automation…", () => RecordMoves(clip, at), "Ctrl+Shift+R",
                !Blend.Protected(_document.Mix).Contains(clip), edit);
            var blend = Group("Transition");
            Item("Blend in from the tune before", () => _document.BlendIn(clip), "X", before is not null, blend);
            Item("Hear the way in", () => Hear(clip), "P", group: blend);
            Item("Loop transition", () => HearLoop(clip), "Shift+P", group: blend);
            Item("Match the beat", () => _document.MatchLeader(clip), "H", !clip.ProtectTempo && clip.Bpm is not null && _document.Leader(clip) is not null, blend);
            Item("Match the key", () => _document.MatchKey(clip), "K", before?.Key is not null && clip.Key is not null, blend);
            Item("Tempo assistant…", () => TempoAssistant(clip));
            Item("Tempo overview…", ShowTempoOverview, "Ctrl+Shift+T");
            Item("Reset base and realign", () => _document.ResetTempo(clip), "R", !MixDocument.HasOwnTempo(clip));
            Item("Remove tempo changes", () => _document.ResetTempo(clip, true), null, MixDocument.HasTempoChanges(clip));
            menu.Items.Add(new Separator());
            Item("Chip sound…", () => ShowSound(clip), "E");
            var colours = new MenuItem { Header = "Colour" };
            for (int i = 0; i < Colours.Tunes.Length; i++)
            {
                int number = i;
                var colour = new MenuItem { Header = Colours.Tunes[i].Name, Icon = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), Background = Colours.Tunes[i].Wave } };
                colour.Click += (_, _) => _document.Edit(() => clip.Colour = number);
                colours.Items.Add(colour);
            }
            menu.Items.Add(colours);
            Item("Duplicate", () => _document.Duplicate(clip), "Ctrl+D");
            Item("Remove", () => _document.Remove(clip), "Delete");
        }
        else
        {
            Item("Whole mix", Timeline.ZoomToFit, "F");
            Item("Find a command…", ShowCommands, "Ctrl+K");
            Item("Mix variants…", ShowVariants, "Ctrl+Shift+V");
            Item("Markers & range…", ShowRanges, "Ctrl+Shift+M");
            Item("DJ sample library…", ShowSamples);
            Item("Blend all", _document.BlendAll, null, _document.Mix.Clips.Count > 1);
            Item("Reset bases and realign", () => ResetProjectTempo(false), "Shift+R", AllTemposButton.IsEnabled);
            Item("Remove tempo changes from all tunes", () => ResetProjectTempo(true), null, _document.Mix.Decks.Any(MixDocument.HasTempoChanges));
            Item("Make the mix from the setlist", () => _ = MakeMix(), "Ctrl+M", _document.Mix.Setlist.Count > 0);
            if (MixDocument.Examples.Length > 0)
            {
                var list = new MenuItem { Header = "Examples" };
                AddExamples(list);
                menu.Items.Add(list);
            }
        }
        menu.Closed += (_, _) => Timeline.Focus();
        menu.Open(Timeline);
        Menu = menu;
    }

    /// <summary>The menu opened last, for the checks.</summary>
    internal ContextMenu? Menu { get; private set; }

    // ---- browser -------------------------------------------------------------------

    private void WireBrowser()
    {
        PreviousHits.Click += (_, _) => Search(false, Math.Max(0, _page - 1), paging: true);
        NextHits.Click += (_, _) => Search(false, _page + 1, paging: true);
        MoreFacts.Click += (_, _) => Search(false, _page, more: true);
        LibraryScanButton.Click += (_, _) => ShowLibraryScan();
        _typing.Tick += (_, _) => { _typing.Stop(); Search(); };
        SearchBox.Text = _settings.LastSearch;
        SearchBox.TextChanged += (_, _) =>
        {
            string query = SearchBox.Text ?? "";
            if (_settings.LastSearch == query) return;
            _settings.LastSearch = query;
            _restoreBrowser = false;
            _activeQuery?.Cancel();
            _typing.Stop();
            _typing.Start();
        };
        FilterButton.Click += (_, _) => ShowFilters();
        // Before the text box, which uses the key for itself.
        SearchBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Down || TuneList.ItemCount == 0) return;
            TuneList.SelectedIndex = Math.Max(0, TuneList.SelectedIndex);
            FocusMarked();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        TuneList.DoubleTapped += (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is null)
                AddMarked(straight: false);
        };
        TuneList.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(TuneList).Properties.IsRightButtonPressed && e.Source is Control { DataContext: TuneItem tune })
                PickSong(tune);
        };
        TuneList.SelectionChanged += (_, _) =>
        {
            AddButton.IsEnabled = TuneList.SelectedItem is TuneItem;
            AddButton.Content = TuneList.Selection.Count > 1 ? $"Add {TuneList.Selection.Count}" : "To setlist";
        };
        AddButton.IsEnabled = false;
        TuneList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F2 && TuneList.SelectedItem is TuneItem tune)
            {
                PickSong(tune);
                e.Handled = true;
                return;
            }
            if (e.Key != Key.Enter || e.Source is Button) return;
            Listen();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        FittingBox.IsChecked = _settings.FittingFirst;
        FittingBox.IsCheckedChanged += (_, _) => { _settings.FittingFirst = FittingBox.IsChecked == true; Search(); };
        _document.Facts.Found += file =>
        {
            _observed.Enqueue(file);
            _factsGrown = true;
        };
        Closed += (_, _) => _reconnecting?.Cancel();
        if (_settings.LibraryMessage is { } message) Say(message);
        ReconnectIfNeeded();
        ListenButton.Click += (_, _) => Listen();
        AddButton.Click += (_, _) => AddMarked(straight: false);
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
        _document.Relocate();
        ReconnectIfNeeded(full: true);
        Search();
    }

    private void ShowFolders()
    {
        HvscText.Text = _settings.HvscFolder ?? "not chosen yet";
        FolderList.Children.Clear();
        foreach (string folder in _settings.Folders)
        {
            var remove = new Button { Content = "Remove", Padding = new Thickness(6, 2) };
            remove.Click += (_, _) => { _settings.Folders.Remove(folder); Reload(); };
            DockPanel.SetDock(remove, Dock.Right);
            FolderList.Children.Add(new DockPanel { Children = { remove, new TextBlock { Text = folder, TextTrimming = TextTrimming.PrefixCharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } } });
        }
    }

    /// <summary>A row has to be on the screen before it can take the keys.</summary>
    private void FocusMarked()
    {
        int index = Math.Max(0, TuneList.SelectedIndex);
        TuneList.ScrollIntoView(index);
        TuneList.UpdateLayout();
        (TuneList.ContainerFromIndex(index) ?? TuneList).Focus();
    }

    private int _page, _finding;
    private readonly HashSet<(string File, int Song)> _attempted = [];
    private bool _restoreBrowser = true;
    private CancellationTokenSource? _activeQuery;
    private void Search()
    {
        _restoreBrowser = false;
        Search(false, 0);
    }

    private async void Search(bool refresh, int page, bool more = false, bool paging = false)
    {
        if (_closing) return;
        if ((_finding != 0 || _typing.IsEnabled) && refresh)
        {
            _factsGrown = true;
            return;
        }
        if (paging || more) _restoreBrowser = false;
        _activeQuery?.Cancel();
        using var source = _activeQuery = new CancellationTokenSource();
        var token = source.Token;
        int turn = _finding = ++_search;
        string query = SearchBox.Text ?? "";
        try
        {
            if (!refresh && !more) _attempted.Clear();
            var request = new LibrarySearch(_settings, _document.Facts, page, _attempted.Count == 0 ? null : new(_attempted));
            if (refresh && TuneList.SelectedItem is TuneItem anchor)
                request.Anchor = (anchor.File, anchor.FixedSong);
            var criteria = request.Criteria;
            FilterButton.Content = criteria.View switch { 1 => "Stars", 2 => "Recent", 3 => "Crate", _ => criteria.HasFilter ? "Filter •" : "Filter" };
            FilterButton.Classes.Set("accent", criteria.View != 0 || criteria.HasFilter);
            (List<TuneItem> items, string status) = await Task.Run(() => _browser.Find(query, request, cancel: token, paging: paging, refresh: refresh || more), token);
            if (token.IsCancellationRequested || turn != _search || _closing)
                return;
            EmptyLibrary.IsVisible = criteria.View == 0 && _settings.HvscFolder is null && _settings.Folders.Count == 0;
            SearchStatus.Text = EmptyLibrary.IsVisible ? "0 tunes" : status;
            ToolTip.SetTip(SearchStatus, status);
            bool moved = _page != request.Page;
            _page = request.Page;
            int pages = (request.Total + LibrarySearch.PageSize - 1) / LibrarySearch.PageSize;
            PreviousHits.IsVisible = NextHits.IsVisible = pages > 1;
            PreviousHits.IsEnabled = _page > 0;
            NextHits.IsEnabled = _page + 1 < pages;
            HitPage.Text = pages > 1 ? $"{_page + 1}/{pages}" : $"{request.Unknown:N0} unknown";
            ToolTip.SetTip(HitPage, status);
            MoreFacts.IsVisible = request.Pending.Count > 0;
            TunePages.IsVisible = pages > 1 || MoreFacts.IsVisible;
            // Not for the list nobody has asked for, which is the whole collection.
            if (!refresh)
            {
                _analysed = query.Trim().Length > 0 || criteria.View != 0 || criteria.HasFilter
                    ? [.. request.Pending.Concat(items.Select(i => (i.File, i.FixedSong ?? request.Songs.GetValueOrDefault(i.File))))
                        .Distinct().Take(MaxAnalysed)] : [];
                _document.Facts.WantSongs(_analysed);
                _attempted.UnionWith(request.Pending);
                _firstShown = null;
            }
            ShowFacts(items);
            if (_settings.FittingFirst)
                items = [.. items.OrderBy(i => i.Rank)];
            // The same hits again, while the index grows, must not take the mark away.
            if (TuneList.ItemsSource is List<TuneItem> old && old.SequenceEqual(items))
                ShowFacts(old);
            else
            {
                var marked = TuneList.SelectedItems!.OfType<TuneItem>().Select(i => (i.File, i.Song)).ToHashSet();
                // Nor the keys from whoever is walking through the list.
                bool walking = TuneList.IsKeyboardFocusWithin;
                var scroll = TuneList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
                var offset = scroll?.Offset ?? default;
                int mark = TuneList.SelectedIndex;
                TuneList.ItemsSource = items;
                foreach (var (index, item) in items.Index())
                    if (marked.Contains((item.File, item.Song))) TuneList.Selection.Select(index);
                if (!refresh && TuneList.SelectedItem is null && marked.Count == 1)
                    TuneList.SelectedItem = items.FirstOrDefault(i => i.File == marked.First().File);
                if (refresh && scroll != null)
                {
                    TuneList.UpdateLayout();
                    if (mark >= 0 && TuneList.SelectedIndex >= 0 && mark != TuneList.SelectedIndex)
                    {
                        double row = items.Count > 0 ? scroll.Extent.Height / items.Count : 0;
                        offset = new Vector(offset.X, Math.Max(0, offset.Y + (TuneList.SelectedIndex - mark) * row));
                    }
                    scroll.Offset = offset;
                }
                else if (moved && items.Count > 0) TuneList.ScrollIntoView(0);
                if (walking && items.Count > 0)
                    FocusMarked();
            }
            if (_restoreBrowser && !_browser.IsBusy)
            {
                _restoreBrowser = false;
                if (_settings.BrowserFile is { } file && TuneList.SelectedItem is null)
                {
                    int selected = items.FindIndex(i => i.File == file && i.Song == _settings.BrowserSong);
                    if (selected < 0) selected = items.FindIndex(i => i.File == file);
                    if (selected >= 0)
                    {
                        TuneList.SelectedIndex = selected;
                        TuneList.ScrollIntoView(selected);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (token.IsCancellationRequested || turn != _search || _closing) return;
            EmptyLibrary.IsVisible = false;
            SearchStatus.Text = e.Message;
        }
        finally
        {
            if (_activeQuery == source) _activeQuery = null;
            if (_finding == turn) _finding = 0;
        }
    }

    private const int MaxAnalysed = LibrarySearch.BatchSize;
    private volatile bool _factsGrown;
    private string? _fitsFor;
    private (string File, int Song)? _firstShown;
    private IReadOnlyList<(string File, int Song)> _analysed = [];

    /// <summary>Tempo and key beside each hit, and whether it goes with the mix as it is.</summary>
    private void ShowFacts(IEnumerable<TuneItem> items, HashSet<string>? changes = null)
    {
        Clip? beside = _document.Selected ?? _document.Mix.Setlist.LastOrDefault() ?? _document.Mix.Clips.MaxBy(MixPlan.EndOf);
        double? bpm = beside?.Bpm * beside?.Speed * beside?.Tempo.At(beside.Out);
        string? key = beside is null ? null : MusicKey.OfClip(beside);
        string fit = $"{bpm:F1} {key}";
        if (changes is { Count: > 0 } && _fitsFor == fit && !_settings.Library.HasCards)
            items = items.Where(i => changes.Contains(i.File));
        _fitsFor = fit;
        var used = _document.Mix.Tunes.Select(c => c.File).ToHashSet();
        var favourites = _settings.Favourites.ToHashSet();
        var index = _settings.Catalogue.Snapshot();
        foreach (TuneItem item in items)
        {
            item.ShowFlags(favourites.Contains(item.File), used.Contains(item.File), item.FixedSong ?? _settings.Songs.GetValueOrDefault(item.File));
            item.Show(_document.Facts.Get(item.File, item.Song), bpm, key);
            item.ShowDetails(index.Card(item.File, item.Song, _document.Facts.Content(item.File)),
                _document.Facts.Energy(item.File, item.Song));
        }
    }

    /// <summary>Twice a second, when something is new.</summary>
    private void RefreshFacts()
    {
        HashSet<string> changed = [];
        while (_observed.TryDequeue(out var path)) changed.Add(path);
        foreach (string file in changed)
            if (_document.Facts.Content(file) is { } content) _settings.Catalogue.Observe(file, content);
        MoreFacts.IsEnabled = !_document.Facts.BrowserBusy && _finding == 0;
        if (TuneList.ItemsSource is not List<TuneItem> items)
            return;
        // The rows on the screen come before the others.
        (string File, int Song)[] shown = [.. TuneList.GetRealizedContainers().Select(c => c.DataContext)
            .OfType<TuneItem>().Select(i => (i.File, i.Song))];
        if (_analysed.Count > 0 && shown.Length > 0 && shown[0] != _firstShown)
        {
            _firstShown = shown[0];
            _document.Facts.WantSongs(shown.Concat(_analysed).Distinct());
        }
        string? before = _fitsFor;
        bool grown = _factsGrown || changed.Count > 0;
        _factsGrown = false;
        ShowFacts(items, changed);
        if ((grown && (_settings.Library.HasMusic || _settings.Library.HasCards || _settings.BrowserOrder is BrowserOrder.BPM or BrowserOrder.Key or BrowserOrder.Energy)) ||
            (_settings.FittingFirst && (grown || before != _fitsFor) && !items.Zip(items.Skip(1)).All(p => p.First.Rank <= p.Second.Rank)))
            Search(true, _page);
    }

    /// <param name="straight">To the end of the mix instead of into the setlist.</param>
    private void AddMarked(bool straight)
    {
        if (TuneList.SelectedItem is not TuneItem tune)
            Say("Mark a tune in the list first.");
        else if (TuneList.Selection.Count > 1)
            AddMany(MarkedSongs(), straight);
        else if (straight)
            AddTune(tune.File, null, null);
        else
            AddToSetlist(tune.File, null);
    }

    private bool AddTune(string file, double? start, int? lane)
    {
        bool first = _document.Mix.Clips.Count == 0;
        if (!_document.Add(file, start, lane, BrowserSong(file))) return false;
        if (_settings.Library.Unused) Search();
        if (first) Timeline.ZoomToFit();
        else ShowScroll();
        return true;
    }

    private bool Monitoring => _document.Monitor.IsAuditioning ||
        _document.Monitor != _document.Player && _document.Monitor.IsPlaying;

    private void Listen()
    {
        if (Monitoring) _document.Monitor.Stop();
        else if (TuneList.SelectedItem is TuneItem tune)
        {
            _document.Audition(tune.File, tune.Song);
            if (_settings.Library.View == 2) Search();
        }
    }

    // ---- dragging in ------------------------------------------------------------------

    private void WireDrag(ListBox list)
    {
        list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            // BPM results can replace the row containers between press and
            // movement. Hold the original item and selection, not the live row.
            _dragStart = (e, e.GetPosition(this), (e.Source as Control)?.DataContext,
                list == SetlistBox ? MarkedIds() : [], list == TuneList ? MarkedSongs() : []);
        }, RoutingStrategies.Tunnel);
        list.AddHandler(PointerReleasedEvent, (_, _) => _dragStart = null, RoutingStrategies.Tunnel);
        list.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (_dragStart is not { } start || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;
            Point moved = e.GetPosition(this) - start.At;
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 8)
                return;
            var data = new DataTransfer();
            switch (start.Item)
            {
                case TuneItem tune:
                    data.Add(DataTransferItem.Create(TuneFormat, tune.File));
                    _draggedTunes = start.Tunes.Contains(tune) ? start.Tunes : null;
                    break;
                case SetlistRow row:
                    var ids = start.Selected.Contains(row.Id) ? start.Selected : [row.Id];
                    data.Add(DataTransferItem.Create(SetlistFormat, System.Text.Json.JsonSerializer.Serialize(ids)));
                    _moving = Positions(ids);
                    break;
                default: return;
            }
            _dragStart = null;
            try { await StartDrag(start.Press, data); }
            finally { _draggedTunes = null; _moving = null; HidePositions(); Timeline.ShowDrop(null); }
        }, RoutingStrategies.Tunnel);
    }

    private void WireDrops()
    {
        foreach (ListBox list in new[] { TuneList, SetlistBox })
            WireDrag(list);

        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            Point at = e.GetPosition(Timeline);
            bool over = new Rect(Timeline.Bounds.Size).Contains(at) && (!e.DataTransfer.Contains(DataFormat.File) || _document.Mix.Clips.Count > 0);
            bool sample = over && e.DataTransfer.Contains(SampleFormat);
            bool takes = sample ||
                e.DataTransfer.Contains(DataFormat.File) || (over || OverSetlist(e)) && (e.DataTransfer.Contains(TuneFormat) || e.DataTransfer.Contains(SetlistFormat));
            e.DragEffects = takes ? DragDropEffects.Copy : DragDropEffects.None;
            Timeline.ShowDrop(takes && over ? at : null, sample);
            if (_moving != null && OverSetlist(e)) ShowPositions(_moving, SetlistPlace(e));
            else HidePositions();
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => { HidePositions(); Timeline.ShowDrop(null); });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            Point at = e.GetPosition(Timeline);
            bool over = new Rect(Timeline.Bounds.Size).Contains(at);
            Timeline.ShowDrop(null);
            (double start, int lane) = Timeline.DropPlace(at);
            if (over && e.DataTransfer.TryGetValue(SampleFormat) is { } sampleId)
            {
                if (_settings.Samples.Find(s => s.Id == sampleId) is { } entry)
                    DropLibrarySample(entry, start);
                return;
            }
            if (e.DataTransfer.TryGetValue(TuneFormat) is { } tune)
            {
                if (_draggedTunes is { Length: > 1 } group && (over || OverSetlist(e)))
                    AddMany(group, over, over ? null : SetlistPlace(e), start, lane);
                else if (over) AddTune(tune, start, lane);
                else if (OverSetlist(e)) AddToSetlist(tune, SetlistPlace(e));
                return;
            }
            if (e.DataTransfer.TryGetValue(SetlistFormat) is { } payload)
            {
                HidePositions();
                string[]? ids;
                try { ids = System.Text.Json.JsonSerializer.Deserialize<string[]>(payload); }
                catch (System.Text.Json.JsonException) { return; }
                if (ids is not { Length: > 0 }) return;
                if (over) PutBlockOnTimeline(ids, start, lane);
                else if (OverSetlist(e))
                {
                    int boundary = SetlistPlace(e);
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) PreviewMove(ids, boundary);
                    else DropBlock(ids, boundary);
                }
                return;
            }
            int place = SetlistPlace(e);
            string[] files = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()];
            if (files.FirstOrDefault(f => f.EndsWith(".sidmix", StringComparison.OrdinalIgnoreCase) || ProjectPackage.IsPackage(f)) is { } mix)
            {
                await OpenProject(mix);
                return;
            }
            List<string> tunes = [];
            bool reload = false;
            foreach (string file in files)
            {
                if (Directory.Exists(file))
                {
                    if (_settings.Folders.Contains(file)) continue;
                    _settings.Folders.Add(file);
                    reload = true;
                }
                else tunes.Add(file);
            }
            if (reload) Reload();
            if (tunes.Count == 0) return;
            if (!over || _document.Mix.Clips.Count == 0)
                AddFiles(tunes, place);
            else
                foreach (string file in tunes)
                    if (AddTune(file, start, lane)) start = MixPlan.EndOf(_document.Mix.Clips[^1]);
        });
    }

    // ---- the selected tune -----------------------------------------------------------------

    /// <summary>One drag of a slider is one step to undo; a double-click goes back to normal.</summary>
    private void WireSlider(Slider slider, double normal, Action<double> set, Action? finish = null)
    {
        string action = slider.Name switch
        {
            "MasterSlider" => "Master volume", "SpeedSlider" => "Base tempo",
            "DriftSlider" => "End tempo", "PitchSlider" => "Pitch",
            { } name => "Adjust " + name.Replace("Slider", "").ToLowerInvariant(),
            _ => "Mix control"
        };
        void Begin()
        {
            if (finish != null || slider != MasterSlider && _document.Selected == null) _document.Begin(action);
            else _document.BeginControl(slider == MasterSlider ? null : _document.Selected, action);
        }
        void End()
        {
            finish?.Invoke();
            _document.End();
        }
        slider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            Begin();
            if (e.ClickCount != 2) return;
            slider.Value = normal;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        slider.AddHandler(PointerReleasedEvent, (_, _) => End(), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        slider.AddHandler(PointerCaptureLostEvent, (_, _) => End(), RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        // By key as well: from the first press to the release it is one step.
        slider.KeyDown += (_, e) =>
        {
            if (e.Key != Key.D0) return;
            Begin();
            slider.Value = normal;
            End();
            e.Handled = true;
        };
        slider.AddHandler(KeyDownEvent, (_, e) => { if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown) Begin(); }, RoutingStrategies.Tunnel);
        slider.AddHandler(KeyUpEvent, (_, _) => End(), RoutingStrategies.Bubble, handledEventsToo: true);
        slider.LostFocus += (_, _) => End();
        slider.ValueChanged += (_, e) =>
        {
            if (_showing) return;
            bool single = !_document.IsEditing;
            if (single) Begin();
            set(e.NewValue);
            if (single) End(); else _document.Touch();
        };
    }

    private void WireInspector()
    {
        void OnClip(Action<Clip> change) { if (!_showing && _document.Selected is { } clip) change(clip); }
        WireSlider(GainSlider, 1, value => OnClip(c => c.Gain = value));
        // Tunes that are blended with this one keep step with it, once the slider is let go.
        bool retimed = false;
        void KeepInStep()
        {
            if (retimed && _document.Selected is { } clip) _document.KeepInStep(clip);
            retimed = false;
        }
        WireSlider(SpeedSlider, 1, value => OnClip(c =>
        {
            if (c.ProtectTempo) return;
            c.SpeedFromLeader = false;
            c.Speed = Math.Abs(value - 1) < 0.002 ? 1 : value;
            (c.SpeedByHand, retimed) = (c.Speed != 1, true);
        }), KeepInStep);
        WireSlider(DriftSlider, 1, value => OnClip(c =>
        {
            Blend.SetDrift(c, Math.Abs(value - 1) < 0.002 ? 1 : value);
            retimed = true;
        }), KeepInStep);
        OriginalTempoButton.Click += (_, _) => OnClip(_document.ResetTempo);
        TempoAssistantButton.Click += (_, _) => OnClip(TempoAssistant);
        LiveTempo.PointerPressed += (_, _) => ShowTempoOverview();
        ToolTip.SetTip(LiveTempo, "Tempo at playhead · Click for tempo overview (Ctrl+Shift+T)");
        WireSlider(PitchSlider, 0, value => OnClip(c => c.Semitones = Math.Round(value)));
        WireSlider(BassSlider, 1, value => OnClip(c => c.Bass.Gain = Centred(value, 1)));
        WireSlider(MidSlider, 1, value => OnClip(c => c.Mid.Gain = Centred(value, 1)));
        WireSlider(TrebleSlider, 1, value => OnClip(c => c.Treble.Gain = Centred(value, 1)));
        WireSlider(FilterSlider, 0, value => OnClip(c => c.Filter = Centred(value, 0)));
        KeepPitchBox.IsCheckedChanged += (_, _) => OnClip(c => _document.EditControl(c, () => c.KeepPitch = KeepPitchBox.IsChecked == true, "Keep pitch"));
        BlendButton.Click += (_, _) => OnClip(_document.BlendIn);
        HearButton.Click += (_, _) => OnClip(Hear);
        MatchKeyButton.Click += (_, _) => OnClip(_document.MatchKey);
        CueButton.Click += (_, _) => OnClip(c => _document.ToggleCue(c, _cursor, Timeline.SnapToBeat));
        BarButton.Click += (_, _) => OnClip(c => _document.SetBar(c, _cursor, snap: true));
        TapButton.Click += (_, _) => OnClip(Tap);
        _tapped.Tick += (_, _) => TakeTaps();
        MatchButton.Click += (_, _) => OnClip(_document.MatchLeader);
        HalfButton.Click += (_, _) => OnClip(c => { if (c.Bpm >= 2 * Beats.MinBpm) _document.SetGrid(c, c.Bpm.Value / 2, c.FirstBeat); });
        DoubleButton.Click += (_, _) => OnClip(c => { if (c.Bpm <= Beats.MaxBpm / 2) _document.SetGrid(c, c.Bpm.Value * 2, c.FirstBeat); });
        GridButton.Click += (_, _) => OnClip(EditGrid);
        SoundButton.Click += (_, _) => OnClip(ShowSound);
        RoleButton.Click += (_, _) => EditVoiceRoles(_document.Selected, _cursor);
        Timeline.RolesRequested += (clip, source) => EditVoiceRoles(clip, _cursor, source);
        DuplicateButton.Click += (_, _) => OnClip(_document.Duplicate);
        RemoveButton.Click += (_, _) => OnClip(_document.Remove);
        SongBox.ValueChanged += (_, _) => OnClip(c =>
        {
            if (SongBox.Value is { } song && (int)song != c.Song) _document.ChangeSong(c, (int)song);
        });
    }

    private void ShowSound(Clip clip) => _ = new SoundWindow(_document, _settings, clip, ClientSize).ShowDialog(this);

    private static readonly int[] BarChoices = [2, 4, 8, 16, 32];

    /// <summary>Plays the way into a tune, from a few seconds before.</summary>
    private void Hear(Clip clip)
    {
        double from = clip.FadeIn is { } fade ? MixDocument.PlaceOf(clip, fade.From) : clip.Start;
        if (_document.Monitor != _document.Player)
        {
            _document.Monitor.Plan = _document.Player.Plan;
            _document.Monitor.Play(Math.Max(0, from - 4));
            Say($"Headphone preview · {clip.Title} · Stop in the browser to end preview.");
            return;
        }
        _cursor = Math.Max(0, from - 4);
        PlayAt(_cursor);
        ShowCursor();
    }

    private void JumpToCue(int direction)
    {
        IEnumerable<double> cues = _document.Mix.Clips.SelectMany(c => c.CuePoints.Where(q => q >= c.In && q <= c.Out).Select(q => MixDocument.PlaceOf(c, q)));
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
            _document.SetGrid(clip, found.Bpm, found.FirstBeat);
            Say($"{clip.Title}: {found.Bpm:F1} BPM from {_taps.Count} taps.");
        }
        _taps.Clear();
    }

    /// <summary>The middle of a knob is easy to hit.</summary>
    private static double Centred(double value, double middle) => Math.Abs(value - middle) < 0.02 ? middle : value;

    private static string Tempo(Clip clip, double speed)
    {
        string change = Math.Abs(speed - 1) < 0.005 ? "original" : $"{speed - 1:+0 %;-0 %}";
        return clip.Bpm is double bpm ? $"{bpm * speed:F1} BPM{(change == "original" ? "" : " " + change)}" : change;
    }

    private static string Decibels(double gain) => gain == 1 ? "original" : gain < 0.003 ? "out" : $"{20 * Math.Log10(gain):+0.0;-0.0} dB";

    private bool _laidOut;

    private void ShowState()
    {
        _showing = true;
        try
        {
            Title = $"{(_document.FilePath is { } path ? Path.GetFileNameWithoutExtension(path) : "New mix")}{(_document.IsModified ? " *" : "")} - SidMixMe";
            UndoButton.IsEnabled = _document.CanUndo;
            RedoButton.IsEnabled = _document.CanRedo;
            ToolTip.SetTip(UndoButton, $"Undo {_document.History.UndoName} (Ctrl+Z) · Right-click for history (Ctrl+H)");
            ToolTip.SetTip(RedoButton, $"Redo {_document.History.RedoName} (Ctrl+Y) · Right-click for history (Ctrl+H)");
            MasterSlider.Value = _document.Mix.Gain;
            Clip? clip = _document.Selected;
            // Up to the first idle moment it is laid out unseen: that takes a while, and the first tune would wait for it.
            Inspector.IsVisible = clip is not null || !_laidOut;
            (Inspector.IsEnabled, Inspector.Opacity) = (clip is not null, clip is not null ? 1 : 0);
            NothingSelected.IsVisible = clip is null;
            Sections.IsVisible = _compact && clip is not null;
            if (clip is not null)
                ShowClip(clip);
            ShowOverview();
            ShowSetlist();
            ShowGuide();
        }
        finally
        {
            _showing = false;
        }
        ShowScroll();
    }

    private void ShowClip(Clip clip)
    {
        string selection = _document.SelectionCount > 1 ? $"{_document.SelectionCount} selected · " : "";
        ClipTitle.Text = selection + (clip.Locked ? "Locked · " : clip.LockTransition ? "Transition locked · " : "") + clip.Title;
        ClipFacts.Text = string.Join("  ·  ", new[]
        {
            clip.Bpm is double found ? $"Original {found:F1} BPM" : _document.IsAnalysing(clip) ? "Looking for the beat…" : "No steady beat found",
            KeyBeside(clip) ?? (clip.Key is { } key ? $"key {key}" : null), TimelineView.Clock(clip.Length, false), clip.Author
        }.Where(s => !string.IsNullOrEmpty(s)));
        ToolTip.SetTip(ClipFacts, ClipFacts.Text);
        ToolTip.SetTip(ClipTitle, selection.Length == 0 ? clip.File :
            $"Move, duplicate and delete affect the group. Other controls edit {clip.Title}. Right-click for locks.");
        ClipColour.Background = Colours.OfClip(_document.Mix, clip).Wave;
        GainSlider.Value = clip.Gain;
        GainText.Text = $"{clip.Gain:P0}";
        ToolTip.SetTip(GainText, $"Manual volume · loudness correction {clip.LevelDb:+0.0;-0.0;0} dB");
        SpeedSlider.IsEnabled = DriftSlider.IsEnabled = !clip.ProtectTempo;
        SpeedSlider.Value = clip.Speed;
        double drift = Blend.Drift(clip);
        ShowSpeed(clip);
        DriftSlider.Value = drift;
        DriftText.Text = drift == 1 ? Blend.OwnTempo(clip).Points.Exists(p => p.Value != 1) ? "Custom curve" : "Steady" : Tempo(clip, clip.Speed * drift);
        ToolTip.SetTip(DriftText, DriftText.Text);
        OriginalTempoButton.IsEnabled = !MixDocument.HasOwnTempo(clip);
        PitchSlider.Value = clip.Semitones;
        PitchText.Text = clip.Semitones == 0 ? "original" : $"{clip.Semitones:+0.##;-0.##} st";
        (BassSlider.Value, MidSlider.Value, TrebleSlider.Value, FilterSlider.Value) = (clip.Bass.Gain, clip.Mid.Gain, clip.Treble.Gain, clip.Filter);
        (BassText.Text, MidText.Text, TrebleText.Text) = (Decibels(clip.Bass.Gain), Decibels(clip.Mid.Gain), Decibels(clip.Treble.Gain));
        FilterText.Text = TimelineView.FilterText(clip.Filter);
        KeepPitchBox.IsChecked = clip.KeepPitch;
        SoundText.Text = clip.Sound?.Reduced is not { } sound ? "" : sound.Engine == SoundEngine.SidLite ? "SIDLite" : "own settings";
        RoleButton.Content = clip.RoleMap is { Edited: true } ? "Roles •" : "Roles…";
        MatchButton.IsEnabled = !clip.ProtectTempo && clip.Bpm is not null && _document.Leader(clip) is not null;
        Clip? before = _document.Previous(clip);
        BlendButton.IsEnabled = before is not null;
        MatchKeyButton.IsEnabled = before is not null && clip.Key is not null && before.Key is not null;
        BarButton.IsEnabled = clip.Bpm is not null;
        GridButton.Content = clip.Analysis is { } analysis ? $"Grid {analysis.Confidence:P0}…" : "Beat grid…";
        HalfButton.IsEnabled = clip.Bpm >= 2 * Beats.MinBpm;
        DoubleButton.IsEnabled = clip.Bpm <= Beats.MaxBpm / 2;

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
        {
            Controls row = ((Grid)VoiceRows.Children[i]).Children;
            ((Slider)row[1]).Value = clip.Tracks[i].Gain;
            Controls switches = ((StackPanel)row[2]).Children;
            (((ToggleButton)switches[0]).IsChecked, ((ToggleButton)switches[1]).IsChecked) = (clip.Tracks[i].Mute, clip.Tracks[i].Solo);
        }
    }

    /// <summary>How the key as heard goes with the tune before.</summary>
    private string? KeyBeside(Clip clip) =>
        _document.Previous(clip) is { } before && MusicKey.OfClip(before) is { } a && MusicKey.OfClip(clip) is { } b
            ? $"{b} {(MusicKey.Fits(a, b) ? "fits" : "clashes with")} {a}" : null;

    private Grid VoiceRow(int track, bool severalChips)
    {
        string name = track % 4 == 3 ? "Samples" : $"Voice {track % 4 + 1}";
        var slider = new Slider { Maximum = 1.5, SmallChange = 0.05, LargeChange = 0.2, [Grid.ColumnProperty] = 1 };
        WireSlider(slider, 1, value => { if (_document.Selected is { } clip && track < clip.Tracks.Count) clip.Tracks[track].Gain = value; });
        ToggleButton Switch(string letter, string tip, bool solo)
        {
            var button = new ToggleButton { Content = letter, Padding = new Thickness(8, 2), FontSize = 11, [ToolTip.TipProperty] = tip };
            button.Classes.Add(solo ? "solo" : "mute");
            button.Click += (_, _) => { if (_document.Selected is { } clip) SwitchVoice(clip, track, solo); };
            return button;
        }
        string key = track < 8 ? $" (Alt+{(track + 1)})" : "", soloKey = track < 8 ? $" (Alt+Shift+{(track + 1)})" : "";
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("80,*,1.45*"), ColumnSpacing = 5,
            Children = { new TextBlock { Text = severalChips ? $"{track / 4 + 1}: {name}" : name, VerticalAlignment = VerticalAlignment.Center }, slider,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 2, Children = { Switch("M", $"Mute {name}{key}", false), Switch("S", $"Solo {name}{soloKey}", true) } } }
        };
    }

    // ---- files --------------------------------------------------------------------------------

    private async Task<string?> PickFolder(string title)
    {
        IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }

    private async Task New()
    {
        if (await MayDiscard())
        {
            _document.New();
            ShowProject();
        }
    }

    private async Task Open()
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open a mix", FileTypeFilter = [OpenFiles, MixFiles, PackageFiles] });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
            await OpenProject(path);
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
        (".wav", new FilePickerFileType("WAV, 24 bits") { Patterns = ["*.wav"] }),
        (".flac", new FilePickerFileType("FLAC, 24 bits, lossless and smaller") { Patterns = ["*.flac"] }),
        (".mp3", new FilePickerFileType("MP3, 320 kbit/s") { Patterns = ["*.mp3"] }),
        (ProjectPackage.Ending, PackageFiles)
    ];

    /// <summary>A name with a known ending says the format itself; any other gets the one of the chosen format.</summary>
    internal static string ExportPath(string path, FilePickerFileType? type) =>
        ExportFiles.Any(f => path.EndsWith(f.Ending, StringComparison.OrdinalIgnoreCase)) ? path
            : path + (ExportFiles.FirstOrDefault(f => f.Type.Name == type?.Name).Ending ?? ".wav");

    private async Task Export()
    {
        if (_export is not null || !_document.Mix.ProjectTunes.Any())
        {
            Say(_export is null ? "Add tunes to the setlist or timeline before exporting." : "Something else is still running.");
            return;
        }
        bool setlistOnly = _document.Mix.Clips.Count == 0;
        SaveFilePickerResult picked = await StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
        {
            // Windows puts the ending of the chosen format on by itself; elsewhere ExportPath does.
            Title = setlistOnly ? "Pack the setlist with its tunes" : "Export the mix",
            DefaultExtension = OperatingSystem.IsWindows() ? setlistOnly ? "7z" : "wav" : null,
            FileTypeChoices = setlistOnly ? [PackageFiles] : [.. ExportFiles.Select(f => f.Type)],
            SuggestedFileName = Path.GetFileNameWithoutExtension(_document.FilePath) ?? "mix"
        });
        if (picked.File?.TryGetLocalPath() is not { } chosen)
            return;
        string path = ExportPath(chosen, setlistOnly ? PackageFiles : picked.SelectedFileType);
        if (setlistOnly && !ProjectPackage.IsPackage(path))
        {
            Say("Use .7z to pack the setlist. Make the mix first for audio export.");
            return;
        }
        if (path != chosen && File.Exists(path))
        {
            // The dialog has only asked about the name without the ending.
            Say($"{Path.GetFileName(path)} exists already. Export again and choose that file to replace it.");
            return;
        }

        if (ProjectPackage.IsPackage(path)) await ExportProject(path);
        else if (await ConfirmTimelineExport() && await ChooseExport(path) is { } options && await ReviewExport(path, options))
        {
            AudioExportJob? job = null;
            await FileWork("Checking export destination", async (_, token) =>
            {
                job = await AudioQueue.EnqueueAsync(path, _document.Snapshot, options, token);
                return null;
            });
            if (job is null || _closing) return;
            NotifyExport(job);
            ShowQueue();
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
        if (_closing || (!_document.IsModified && _fileWork is null && _audioQueue?.Active != true))
        {
            _closing = true;
            return;
        }
        e.Cancel = true;
        if (_audioQueue?.Active == true && !await AllowCancelQueue()) return;
        if (_fileWork is { } running)
        {
            _export?.Cancel();
            await running.Task;
        }
        if (await MayDiscard())
        {
            _closing = true;
        if (_audioQueue is not null) await _audioQueue.CancelAll(_keepExports);
            Close();
        }
    }
}
