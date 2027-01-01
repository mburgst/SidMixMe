using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

/// <summary>A tune in the setlist as it is shown.</summary>
internal sealed record SetlistRow(string Id, string Number, string Title, string Facts, string Tip, IBrush Rating,
    string State, IBrush StateColour, bool Locked);
internal sealed record MixRow(Clip Clip, string Time, string Title, string Tempo, IBrush Colour);

internal sealed partial class MainWindow
{
    private static readonly DataFormat<string> SetlistFormat = DataFormat.CreateStringApplicationFormat("sidmixme-setlist");
    private static readonly int[] Limits = [0, 6, 10, 15];

    private static readonly (int Seconds, string Text)[] Lengths =
        [(0, "Whole"), (240, "4 minutes at most"), (180, "3 minutes at most"), (120, "2 minutes at most"), (90, "1:30 at most"), (60, "1 minute at most")];

    private Clip? Listed => SetlistBox.SelectedItem is SetlistRow row ? _document.Mix.Setlist.Find(c => c.Id == row.Id) : null;
    private SetlistLinks _links = new([], 0, false);

    private void WireSetlist()
    {
        SetlistsButton.Click += (_, _) => ManageSetlists();
        MakeMixButton.Click += async (_, _) => await MakeMix();
        StartMixButton.Click += async (_, _) => await MakeMix();
        QuickMixButton.Click += async (_, _) => await MakeMix(quick: true);
        MakeMixButton.ContextRequested += (_, e) =>
        {
            var menu = new ContextMenu();
            static void Item(ContextMenu menu, string title, Action run)
            {
                var item = new MenuItem { Header = title };
                item.Click += (_, _) => run();
                menu.Items.Add(item);
            }
            Item(menu, "Quick Mix · use available measurements", () => _ = MakeMix(quick: true));
            Item(menu, "Mix studio…", () => _ = MakeMix(studio: true));
            if (_document.Mix.Clips.Count > 0) Item(menu, "Optimize mix · keep edits", () => _ = MakeMix(optimize: true));
            if (_document.Mix.Decks.Skip(1).Any()) Item(menu, "Optimize warnings only…", () => _ = MakeMix(warningsOnly: true));
            menu.Open(MakeMixButton);
            e.Handled = true;
        };
        PickButton.Click += async (_, _) => await PickSids();
        FilesButton.Click += async (_, _) => await PickSids();
        StartFoldersButton.Click += (_, _) => FoldersButton.Flyout?.ShowAt(StartFoldersButton);
        ExamplesButton.IsVisible = MixDocument.Examples.Length > 0;
        ExamplesButton.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            AddExamples(menu);
            menu.Open(ExamplesButton);
            Menu = menu;
        };
        AllTemposButton.Click += (_, _) => ResetProjectTempo(false);
        var removeTempo = new MenuItem { Header = "Remove all tempo changes, including glides" };
        removeTempo.Click += (_, _) => ResetProjectTempo(true);
        var overview = new MenuItem { Header = "Tempo overview…" };
        overview.Click += (_, _) => ShowTempoOverview();
        AllTemposButton.ContextMenu = new ContextMenu { Items = { overview, removeTempo } };
        SortButton.Click += async (_, _) => await MakeMix(sort: true);
        SmartBox.IsCheckedChanged += (_, _) =>
        {
            if (!_showing) _document.SetOptions(_document.Options with { SmartTransitions = SmartBox.IsChecked == true });
        };
        TargetButton.Click += (_, _) => ChooseTarget();
        EnergyButton.Click += (_, _) => ChooseEnergy();
        SampleLibraryButton.Click += (_, _) => { OptionsButton.Flyout?.Hide(); ShowSamples(); };
        TransitionsButton.Click += (_, _) => ShowTransitions();
        LevelBox.IsCheckedChanged += (_, _) =>
        {
            if (!_showing) _document.SetOptions(_document.Options with { LevelVolumes = LevelBox.IsChecked == true });
        };
        ToMixButton.Click += (_, _) => PutListed();
        DropButton.Click += (_, _) => DropListed();
        SetlistBox.DoubleTapped += (_, e) =>
        {
            if (e.Source is not Control { DataContext: SetlistRow row } control || control is Button ||
                control.FindAncestorOfType<Button>() is not null) return;
            RevealListed(row.Id);
            e.Handled = true;
        };
        SetlistBox.SelectionChanged += (_, _) => { if (!_restoringRows) ShowSetlistButtons(); };
        SetlistBox.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(SetlistBox).Properties.IsRightButtonPressed || (e.Source as Control)?.DataContext is not SetlistRow row)
                return;
            if (!MarkedIds().Contains(row.Id)) SetlistBox.SelectedItem = row;
            if (SetlistBox.Selection.Count > 1) ShowBlockMenu(SetlistBox.Selection.Count);
            else ShowSetlistMenu();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        LimitBox.ItemsSource = Limits.Select(n => n == 0 ? "Unlimited" : $"±{n}%").ToArray();
        LimitBox.SelectionChanged += (_, _) =>
        {
            if (_showing || LimitBox.SelectedIndex < 0) return;
            _document.SetOptions(_document.Options with { MaxTempoPercent = Limits[LimitBox.SelectedIndex] });
            if (_document.Mix.Clips.Count > 1)
                Say("Press Blend all to apply the limit. Tunes with no common tempo will fade without beat matching.");
        };
        LengthBox.ItemsSource = Lengths.Select(l => l.Text).ToArray();
        LengthBox.SelectionChanged += (_, _) =>
        {
            if (!_showing && LengthBox.SelectedIndex >= 0)
                _document.SetOptions(_document.Options with { MostSeconds = Lengths[LengthBox.SelectedIndex].Seconds });
        };
        foreach (ComboBox box in new[] { TempoChoice, MixTempoBox })
        {
            box.ItemsSource = new[] { "Glide", "Median", "DJ Club", "DJ Classic", "DJ Creative" };
            ToolTip.SetTip(box, "Apply with Make the mix or Blend all. DJ Club varies rhythm and bass, DJ Classic favours smooth phrases, DJ Creative adds fills and layers.");
            box.SelectionChanged += (_, _) =>
            {
                if (_showing || box.SelectedIndex < 0) return;
                int index = box.SelectedIndex;
                _document.SetOptions(_document.Options with
                {
                    MedianTempo = index == 1, DjMix = index >= 2,
                    Mode = index >= 2 ? (DjMode)(index - 2) : _document.Options.Mode
                });
                if (_document.Mix.Clips.Count > 1)
                    Say("Press Blend all to apply the mix mode. Manually set speeds are kept.");
            };
        }
        foreach (ComboBox box in new[] { BarsBox, MixBarsBox })
        {
            box.ItemsSource = BarChoices.Select(n => $"{n} bars").ToArray();
            box.SelectionChanged += (_, _) =>
            {
                if (!_showing && box.SelectedIndex >= 0)
                    _document.SetOptions(_document.Options with { Bars = BarChoices[box.SelectedIndex] });
            };
        }
        foreach (CheckBox box in new[] { SwapBassBox, MixSwapBassBox })
        {
            box.IsCheckedChanged += (_, _) =>
            {
                if (!_showing) _document.SetOptions(_document.Options with { SwapBass = box.IsChecked == true });
            };
        }
    }

    private async Task PickSids()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add SID files to the setlist", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("SID tunes") { Patterns = ["*.sid", "*.SID"] }]
        });
        if (files.Count > 0) AddFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private void AddFiles(IEnumerable<string> files, int? index = null)
    {
        var (added, errors) = _document.AddFiles(files, index);
        if (added.Count > 0) MarkListed(added[^1].Id);
        Say(errors.Count == 0
            ? $"Added {added.Count} to the setlist. Drag to reorder, then press {MakeMixButton.Content}."
            : $"Added {added.Count}, skipped {errors.Count}. {errors[0]}");
    }

    private void AddExamples(ItemsControl list)
    {
        foreach (string example in MixDocument.Examples)
        {
            var one = new MenuItem { Header = Path.GetFileNameWithoutExtension(example) };
            one.Click += async (_, _) => await OpenProject(example);
            list.Items.Add(one);
        }
    }

    private void ChooseMixRow(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MixRow row }) return;
        _document.Select(row.Clip);
        Timeline.Reveal(row.Clip);
        Timeline.Focus();
    }

    private void PlayMixRow(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MixRow row }) Hear(row.Clip);
    }

    private void ShowOverview()
    {
        Mix mix = _document.Mix;
        AutoMixOptions options = _document.Options;
        LimitBox.SelectedIndex = Array.IndexOf(Limits, options.MaxTempoPercent);
        LevelBox.IsChecked = options.LevelVolumes;
        SmartBox.IsEnabled = !options.DjMix;
        SmartBox.IsChecked = options.SmartTransitions || options.DjMix;
        TargetButton.Content = options.TargetSeconds > 0 ? TimelineView.Clock(options.TargetSeconds, false) + "…" : "No target…";
        EnergyButton.Content = EnergyName(options.Energy) + "…";
        LengthBox.SelectedIndex = Array.FindIndex(Lengths, l => l.Seconds == options.MostSeconds);
        TempoChoice.SelectedIndex = MixTempoBox.SelectedIndex = options.DjMix ? 2 + (int)options.Mode : options.MedianTempo ? 1 : 0;
        BarsBox.SelectedIndex = MixBarsBox.SelectedIndex = Array.IndexOf(BarChoices, options.Bars);
        SwapBassBox.IsChecked = MixSwapBassBox.IsChecked = options.SwapBass;
        bool empty = mix.Clips.Count == 0;
        int count = mix.Setlist.Count;
        Welcome.IsVisible = empty;
        QuickMixButton.IsVisible = StartMixButton.IsVisible = count > 0;
        PickButton.Classes.Set("accent", count == 0);
        MakeMixButton.Content = empty ? "Make the mix" : mix.QuickMix ? "Optimize mix" : "Update mix…";
        WelcomeTitle.Text = count == 0 ? "SidMixMe" : count == 1 ? "1 tune in your setlist" : $"{count} tunes in your setlist";
        WelcomeHint.Text = count == 0
            ? "Add SID files or double-click tunes in the browser to start your setlist."
            : "Drag to reorder. Use … beside a tune to set its length or pin it.";
        MixLength.Text = $"Mix  {TimelineView.Clock(_document.Player.Plan.Length, false)}";
        int tunes = mix.Decks.Count(), samples = mix.Clips.Count - tunes;
        BlendAllButton.IsEnabled = tunes > 1;
        AllTemposButton.IsEnabled = mix.Clips.Any(c => !MixDocument.HasOwnTempo(c));
        string mode = options.DjMix ? $"DJ {options.Mode} · loops and voice swaps" : options.MedianTempo
            ? Blend.MedianTempo(empty ? mix.Setlist : mix.Decks) is double bpm ? $"Median {bpm:F1} BPM" : "Median of detected tempos"
            : "Smooth tempo changes";
        ShowTransitionSummary(mode, options);

        if (!NothingSelected.IsVisible) return;
        OverviewTitle.Text = empty ? "3  Mix settings" : $"3  Timeline  ·  {tunes} {(tunes == 1 ? "tune" : "tunes")}"
            + (samples == 0 ? "" : $"  ·  {samples} {(samples == 1 ? "sample" : "samples")}");
        string duration = options.MostSeconds == 0 ? "Whole tunes" : $"Up to {TimelineView.Clock(options.MostSeconds, false)} per tune";
        OverviewHint.Text = empty
            ? $"{duration}  ·  {options.Bars} bars per transition. Change these under Options."
            : "Click a title to edit the tune or press Hear to preview its transition.";
        MixGuide.IsVisible = empty;
        OverviewList.IsVisible = !empty;
        List<MixRow> rows = [.. mix.Clips.OrderBy(c => c.Start).Select(c => new MixRow(c,
            TimelineView.Clock(c.Start, false), c.Title, c.Bpm is double b ? $"{b * c.Speed:F1} BPM" : "", Colours.OfClip(mix, c).Title))];
        if (OverviewList.ItemsSource is not List<MixRow> old || !old.SequenceEqual(rows))
            OverviewList.ItemsSource = rows;
    }

    /// <summary>What a key does in the setlist.</summary>
    private Action? SetlistAction(Key key, bool control, bool alt, bool shift) => key switch
    {
        Key.D when control => DuplicateListed,
        Key.A when control => () => MarkBlock(_document.Mix.Setlist.Select(c => c.Id)),
        Key.Enter when control => PutListed,
        Key.Enter => ListenToListed,
        Key.F2 when SetlistBox.Selection.Count > 1 => EditBlock,
        Key.F2 when Listed is { } tune => () => EditListed(tune),
        Key.F3 when Listed is { } tune => () => FindBridge(tune, replace: shift),
        Key.Delete or Key.Back => DropListed,
        Key.Up or Key.Down when alt && Listed is not null => () => StepListed(key == Key.Up ? -1 : 1),
        _ => null
    };

    private void AddToSetlist(string file, int? index)
    {
        if (_document.AddToSetlist(file, index, BrowserSong(file)) is not { } clip)
            return;
        if (_settings.Library.Unused) Search();
        MarkListed(clip.Id);
        int count = _document.Mix.Setlist.Count;
        Say($"{clip.Title} added to the setlist. {(count == 1 ? "Double-click another tune to add it." : $"Press {MakeMixButton.Content} to blend the tunes.")}");
    }

    private void MarkListed(string id)
    {
        SetlistBox.SelectedItem = (SetlistBox.ItemsSource as List<SetlistRow>)?.Find(r => r.Id == id);
        if (SetlistBox.SelectedItem is { } row)
            SetlistBox.ScrollIntoView(row);
    }

    private void PutListed()
    {
        PutBlockOnTimeline(MarkedIds(), null, null);
    }

    internal void RevealListed(string id)
    {
        if (_links.Entries.GetValueOrDefault(id)?.First is not { } clip)
        {
            PutFromSetlist(id, null, null);
            return;
        }
        _document.Select(clip);
        Timeline.Reveal(clip);
        Timeline.Focus();
        Seek(clip.Start);
    }

    internal async Task<bool> ConfirmTimelineExport()
    {
        if (!_links.NeedsUpdate || _document.Mix.Clips.Count == 0) return true;
        var dialog = PanelWindow("Setlist changes", 506);
        var use = new Button { Content = "Export timeline" };
        var update = new Button { Content = "Update mix…", Classes = { "accent" }, IsEnabled = _document.Mix.Setlist.Count > 0 };
        use.Click += (_, _) => dialog.Close(true);
        update.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(16), Spacing = 12, Children =
            {
                new TextBlock { Text = _links.Summary, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse(Colours.Warning) },
                new TextBlock { Text = "Audio export uses the current timeline. You can review your changes first and export again after applying them.", TextWrapping = TextWrapping.Wrap },
                DialogButtons(dialog, "Cancel", use, update)
            }
        };
        var decision = await dialog.ShowDialog<bool?>(this);
        if (decision == false) await MakeMix();
        return decision == true;
    }

    private void PutFromSetlist(string id, double? start, int? lane)
        => PutBlockOnTimeline([id], start, lane);

    private void PutBlockOnTimeline(string[] ids, double? start, int? lane)
    {
        bool first = _document.Mix.Clips.Count == 0;
        _document.PutBlock(ids, start, lane);
        if (first) Timeline.ZoomToFit();
        else ShowScroll();
    }

    private void DropListed()
    {
        var ids = MarkedIds().ToHashSet();
        if (ids.Count == 0) return;
        int index = _document.Mix.Setlist.FindIndex(c => ids.Contains(c.Id));
        _document.Edit(() => _document.Mix.Setlist.RemoveAll(c => ids.Contains(c.Id)), "Remove from setlist");
        SetlistBox.SelectedIndex = Math.Min(index, SetlistBox.ItemCount - 1);
    }

    private void ListenToListed()
    {
        if (_document.Monitor.IsAuditioning) _document.Monitor.Stop();
        else if (Listed is { } clip) _document.Audition(clip.File, clip.Song, clip.Sound);
    }

    private void EditListed(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SetlistRow row }) return;
        if (SetlistBox.Selection.Count > 1 && MarkedIds().Contains(row.Id)) { EditBlock(); return; }
        SetlistBox.SelectedItem = row;
        if (Listed is { } tune) EditListed(tune);
    }

    private void EditListed(Clip tune)
    {
        var dialog = PanelWindow("Setlist tune", 400);
        var pin = new CheckBox { Name = "PinPosition", Content = "Keep this position in Best order", IsChecked = tune.Pinned };
        var skip = new CheckBox { Name = "SkipLeveling", Content = "Exclude from loudness matching", IsChecked = tune.SkipLeveling };
        var mode = new ComboBox
        {
            Name = "DurationMode", ItemsSource = new[] { "Use project setting", "Whole tune", "Limit in seconds" },
            SelectedIndex = tune.MaxSeconds switch { null => 0, 0 => 1, _ => 2 }, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var seconds = new TextBox
        {
            Name = "DurationSeconds", Text = (tune.MaxSeconds is > 0 ? tune.MaxSeconds.Value : Math.Max(1, (int)Math.Ceiling(tune.Length))).ToString(),
            IsVisible = mode.SelectedIndex == 2, MaxLength = 4, PlaceholderText = "1 to 3600 seconds"
        };
        var error = new TextBlock { Foreground = Brush.Parse(Colours.Bad), IsVisible = false };
        seconds.TextChanged += (_, _) => error.IsVisible = false;
        mode.SelectionChanged += (_, _) =>
        {
            error.IsVisible = false;
            seconds.IsVisible = mode.SelectedIndex == 2;
        };
        var apply = new Button { Content = "Apply", Classes = { "accent" }, IsDefault = true };
        apply.Click += (_, _) =>
        {
            bool valid = int.TryParse(seconds.Text, out int limit) && limit is >= 1 and <= 3600;
            if (mode.SelectedIndex == 2 && !valid)
            {
                (error.Text, error.IsVisible) = ("Enter 1 to 3600 seconds.", true);
                seconds.Focus();
                return;
            }
            _document.Edit(() =>
            {
                tune.Pinned = pin.IsChecked == true;
                tune.SkipLeveling = skip.IsChecked == true;
                tune.MaxSeconds = mode.SelectedIndex switch { 0 => null, 1 => 0, _ => limit };
            });
            dialog.Close();
        };
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(18), Spacing = 10,
            Children =
            {
                new TextBlock { Text = tune.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = $"Play time when building the mix  ·  source {TimelineView.Clock(tune.Length, false)}" },
                mode, seconds, error, pin, skip, DialogButtons(dialog, "Cancel", apply)
            }
        };
        _ = dialog.ShowDialog(this);
    }

    private void ShowSetlistMenu()
    {
        if (Listed is not { } clip)
            return;
        var menu = new ContextMenu();
        void Item(ItemsControl to, string text, Action act, bool on = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = on };
            item.Click += (_, _) => act();
            to.Items.Add(item);
        }
        int index = _document.Mix.Setlist.IndexOf(clip), songs = 1;
        try { songs = SidFile.Parse(StemService.ReadSid(clip.File)).Songs; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        Item(menu, _document.Monitor.IsAuditioning ? "Stop" : "Listen", ListenToListed);
        Item(menu, "Add to mix", PutListed);
        Item(menu, "Show on timeline", () => RevealListed(clip.Id), _links.Entries.GetValueOrDefault(clip.Id)?.First is not null);
        Item(menu, "Find in setlist…", FindListed);
        Item(menu, "Manage setlists…", ManageSetlists);
        Item(menu, "Find bridge before…", () => FindBridge(clip), index > 0);
        Item(menu, "Preview move…", () => PreviewMove([clip.Id]), _document.Mix.Setlist.Count > 1);
        Item(menu, "Replace tune…", () => FindBridge(clip, replace: true), _document.Mix.Setlist.Count > 1);
        Item(menu, "Play time and position…", () => EditListed(clip));
        Item(menu, "Must Play…", () => ShowHighlights(clip));
        Item(menu, "Beat grid…", () => EditGrid(clip));
        Item(menu, "Tempo assistant…", () => TempoAssistant(clip));
        Item(menu, clip.Pinned ? "Unpin position" : "Pin position", () => _document.Edit(() => clip.Pinned = !clip.Pinned));
        if (songs > 1)
        {
            var choice = new MenuItem { Header = $"Song {clip.Song} of {songs}" };
            for (int i = 1; i <= songs; i++)
            {
                int song = i;
                Item(choice, song == clip.Song ? $"{song}  ✓" : $"{song}", () => { if (song != clip.Song) _document.ChangeSong(clip, song); });
            }
            menu.Items.Add(choice);
        }
        menu.Items.Add(new Separator());
        Item(menu, "Up", () => _document.MoveInSetlist(clip.Id, index - 1), index > 0);
        Item(menu, "Down", () => _document.MoveInSetlist(clip.Id, index + 1), index < _document.Mix.Setlist.Count - 1);
        Item(menu, "Duplicate", DuplicateListed);
        Item(menu, "Remove", DropListed);
        menu.Open(SetlistBox);
        Menu = menu;
    }

    private static readonly IBrush[] RatingColours =
        [Brushes.Transparent, Brush.Parse(Colours.Soft), Brush.Parse(Colours.Bad), Brush.Parse(Colours.Warning), Brush.Parse("#5FD38D")];
    private readonly Blend.PlanCache _estimateCache = new();
    private readonly record struct EstimateInput(string Id, int Song, double Length, int? Limit, double? Bpm,
        string? Key, TuneAnalysis? Analysis, double Beat, bool Skip, bool Grid, HotCue[]? Hot, BeatAnchor[]? Anchors,
        double In, int? TempoLimit, TempoBounds? Directional, bool ProtectTempo, double Speed, double Gain, TransitionSettings? Transition, MixRange[]? Highlights);
    private EstimateInput[] _estimated = [];
    private AutoMixOptions? _estimateOptions;
    private (double Seconds, TransitionRating[] Transitions) _estimate = (0, []);
    private CancellationTokenSource? _estimating;

    private async Task EstimateLater(AutoMixOptions options, CancellationTokenSource work)
    {
        try
        {
            var cancel = work.Token;
            await Task.Delay(140, cancel);
            if (_closing || cancel.IsCancellationRequested) return;
            Clip[] snapshot = [.. _document.Mix.Setlist.Select(c => c.Copy())];
            var estimate = await Task.Run(() =>
            {
                // A cancelled worker can still be finishing a fade. Never wait
                // for it on the UI thread or share mutable entries concurrently.
                lock (_estimateCache) return AutoMix.Estimate(snapshot, options, cancel, _estimateCache);
            }, cancel);
            if (!_closing && !cancel.IsCancellationRequested && _estimating == work)
            {
                _estimate = estimate;
                _estimating = null;
                ShowSetlist();
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            if (!_closing && !work.IsCancellationRequested) Say($"Cannot estimate the mix. {e.Message}");
        }
        finally
        {
            if (_estimating == work) _estimating = null;
            work.Dispose();
        }
    }

    private void ShowSetlist()
    {
        List<Clip> setlist = _document.Mix.Setlist;
        string active = _document.Mix.ActiveName;
        ActiveSetlist.Text = _document.Mix.SetlistName == null && _document.Mix.OtherSetlists == null ? "2  Setlist ▾" : $"2  {active} ▾";
        ToolTip.SetTip(SetlistsButton, $"{active}  ·  Manage setlists, transfer tunes or import and export lists");
        var state = setlist.Select(c => new EstimateInput(c.Id, c.Song, c.Length, c.MaxSeconds, c.Bpm, c.Key, c.Analysis,
            c.FirstBeat, c.SkipLeveling, c.GridByHand, c.HotCues, c.GridAnchors, c.In, c.TempoLimit, c.Directional, c.ProtectTempo,
            c.Speed, c.Gain, c.Transition, c.MustPlay)).ToArray();
        if (_estimateOptions != _document.Options || !_estimated.SequenceEqual(state))
        {
            _estimated = state;
            _estimateOptions = _document.Options;
            _estimating?.Cancel();
            _estimating = null;
            _estimate = (0, []);
            if (setlist.Count > 0) _ = EstimateLater(_estimateOptions, _estimating = new CancellationTokenSource());
        }
        bool Waiting(int i) => _estimate.Transitions.Length < i || _document.IsAnalysing(setlist[i]) || _document.IsAnalysing(setlist[i - 1]);
        int Rating(int i) => i == 0 ? 0 : Waiting(i) ? 1 : _estimate.Transitions[i - 1].Score switch { >= 75 => 4, >= 45 => 3, _ => 2 };
        string Reason(int i) => i == 0 ? "Start of the setlist" : Waiting(i) ? "Analysing this transition…" : _estimate.Transitions[i - 1].Reason;
        string TempoPolicy(Clip c) => c.ProtectTempo ? "Original tempo protected. " :
            c.Directional?.Describe(c.TempoLimit ?? _document.Options.MaxTempoPercent) is { } limits ? $"Tempo limits {limits}. " : "";
        EntryLink Link(Clip c) => _links.Entries.GetValueOrDefault(c.Id) ?? new(null, false, false, false, null);
        bool built = _document.Mix.Clips.Count != 0;
        List<SetlistRow> rows = [.. setlist.Select((c, i) => new SetlistRow(c.Id, $"{i + 1}{(c.Pinned ? " •" : "")}", (c.HasHighlights ? "★ " : "") + c.Title,
            string.Join("  ", new[] { c.Bpm is double bpm ? $"{(_document.IsProvisional(c) ? "≈" : "")}{bpm:F0} BPM" : _document.IsAnalysing(c) && !_document.HasQuickResult(c) ? "…" : "no beat", c.Key,
                c.MaxSeconds switch { null => TimelineView.Clock(c.Length, false), 0 => "Whole", int n => $"≤{TimelineView.Clock(n, false)}" } }.OfType<string>()),
            $"{c.Title}, {c.Author}{(c.Song > 1 ? $", song {c.Song}" : "")}\n{(c.HasHighlights ? $"Must Play · {c.MustPlay!.Length} ranges\n" : "")}{Link(c).Explain}\n{Reason(i)}\n{TempoPolicy(c)}{(c.Pinned ? "Pinned for Best order. " : "")}Drag to move. Shift-drop to preview both handovers. F2 to edit, F3 to find a bridge.\n{c.File}",
            RatingColours[Rating(i)], built ? Link(c).Status : "",
            RatingColours[Link(c).Pending ? 3 : Link(c).Warning is not null ? 2 : 4], Link(c).Locked))];
        if (SetlistBox.ItemsSource is not List<SetlistRow> old || !old.SequenceEqual(rows))
        {
            string[] marked = MarkedIds();
            bool walking = SetlistBox.IsKeyboardFocusWithin;
            SetlistBox.ItemsSource = rows;
            MarkBlock(marked);
            if (walking && SetlistBox.SelectedIndex >= 0)
            {
                SetlistBox.UpdateLayout();
                (SetlistBox.ContainerFromIndex(SetlistBox.SelectedIndex) ?? SetlistBox).Focus();
            }
        }
        SetlistEmpty.IsVisible = rows.Count == 0;
        int pending = setlist.Count(_document.IsAnalysing);
        string duration = _estimate.Seconds > 0 ? TimelineView.Clock(_estimate.Seconds, false) : "…";
        string source = TimelineView.Clock(setlist.Sum(c => c.Length), false);
        int details = setlist.Count(_document.HasQuickResult);
        SetlistFacts.Text = rows.Count == 0 ? "" : pending > 0 ? details == pending ? $"Details {pending}…" : $"Grid {pending - details}…" :
            _compact ? $"{rows.Count} · ≈{duration}" : $"{source} → ≈{duration}";
        var target = _estimate.Seconds > 0 ? TargetDifference(_estimate.Seconds, _document.Options) : "";
        bool changed = built && _links.NeedsUpdate;
        if (changed) SetlistFacts.Text = "Δ " + SetlistFacts.Text;
        _listDuration = SetlistFacts.Text ?? "";
        SetlistFacts.Foreground = RatingColours[changed ? 3 : 1];
        string changes = changed ? $"\n{_links.Summary}" : "";
        string stages = pending == 0 ? "" : $"\nGrid pending: {pending - details} · ≈ BPM is a first estimate from 30 s. Measuring loudness, sections and roles: {details}. You can reorder or add to the timeline now.";
        ToolTip.SetTip(SetlistFacts, $"{rows.Count} tunes · source {source} · estimated mix {duration}{target}{changes}{stages}\nGreen means a good fit, amber needs adjustment, red is difficult, grey is pending.\n✓ On timeline   + New   Δ Changed   ↕ Moved   ! Check transition");
        ShowSetlistButtons();
    }

    private void ShowSetlistButtons()
    {
        int selected = SetlistBox.Selection.Count;
        SetlistFacts.Text = selected > 1 ? $"{selected} selected" : _listDuration;
        int count = _document.Mix.Setlist.Count;
        QuickMixButton.IsEnabled = StartMixButton.IsEnabled = MakeMixButton.IsEnabled = count > 0 && _export is null;
        SortButton.IsEnabled = count > 2 && _export is null && !_document.Mix.Setlist.Any(_document.IsAnalysing);
        ToMixButton.IsEnabled = DropButton.IsEnabled = SetlistBox.SelectedItem is not null;
    }

    private bool OverSetlist(DragEventArgs e) => new Avalonia.Rect(SetlistPanel.Bounds.Size).Contains(e.GetPosition(SetlistPanel));

    /// <summary>The place in the setlist where something is dropped; for a tune that is moved, its new one.</summary>
    private int SetlistPlace(DragEventArgs e)
    {
        int count = _document.Mix.Setlist.Count;
        if (!OverSetlist(e))
            return count;
        // A pending refresh must not make a drop at the top look like a drop
        // after the last row merely because containers are still unmeasured.
        SetlistBox.UpdateLayout();
        double y = e.GetPosition(SetlistBox).Y;
        int place = count, last = -1;
        foreach (var row in SetlistBox.GetRealizedContainers())
        {
            int i = SetlistBox.IndexFromContainer(row);
            if (i < 0 || Avalonia.VisualExtensions.TranslatePoint(row, new Avalonia.Point(0, row.Bounds.Height / 2), SetlistBox) is not { } middle)
                continue;
            last = Math.Max(last, i);
            if (y < middle.Y) place = Math.Min(place, i);
        }
        return place == count && last >= 0 ? last + 1 : place;
    }

    internal async Task MakeMix(bool sort = false, bool quick = false, bool optimize = false, bool warningsOnly = false, bool studio = false)
    {
        if (_export is not null || _document.Mix.Setlist.Count == 0)
        {
            Say(_export is null ? "The setlist is empty. Double-click some tunes on the left first." : "Something else is still running.");
            return;
        }
        bool existing = _document.Mix.Clips.Count > 0;
        bool update = existing && (warningsOnly || quick || optimize || _document.Mix.QuickMix);
        bool review = studio || sort || existing || !quick && _document.Options.TargetSeconds > 0;
        if (!sort && existing && !update)
        {
            var dialog = PanelWindow("Update the timeline", 500);
            bool locks = _document.Mix.Clips.Any(c => c.Locked || c.LockTransition);
            var keep = new Button { Content = "Update mix", Classes = { "accent" }, IsDefault = true };
            var rebuild = new Button { Content = "Rebuild all", IsEnabled = !locks };
            keep.Click += (_, _) => dialog.Close(true);
            rebuild.Click += (_, _) => dialog.Close(false);
            dialog.Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 14, Children =
                {
                    new TextBlock { Text = "Update mix keeps manual cuts, effects and transitions while applying your setlist changes.", TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = locks ? "Unlock the protected tunes and transitions before rebuilding from scratch." : "Rebuild all replaces the timeline. Undo either action with Ctrl+Z.", TextWrapping = TextWrapping.Wrap },
                    DialogButtons(dialog, "Cancel", rebuild, keep)
                }
            };
            if (await dialog.ShowDialog<bool?>(this) is not bool choice) return;
            update = choice;
        }
        _export = new CancellationTokenSource();
        ShowSetlistButtons();
        WorkBar.IsVisible = CancelButton.IsVisible = true;
        try
        {
            bool applied = !review;
            async Task<bool> Preview(MixProposal result) => applied = warningsOnly
                ? await ChooseTransitions(this, result, true) : await ReviewPlan(result, update, quick);
            string done = await _document.MakeMix((what, share) => { Say($"{what}…"); WorkBar.Value = share; }, _export.Token,
                update, review ? Preview : null, sort, quick, warningsOnly);
            if (!sort && applied) ShowProject();
            Say(done);
        }
        catch (OperationCanceledException)
        {
            Say("Mix cancelled. The timeline was left unchanged.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            Say($"No mix could be made: {e.Message}");
        }
        finally
        {
            _export.Dispose();
            _export = null;
            ShowSetlistButtons();
            WorkBar.IsVisible = CancelButton.IsVisible = false;
        }
    }
}
