using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

/// <summary>A tune in the setlist as it is shown.</summary>
internal sealed record SetlistRow(string Id, string Number, string Title, string Facts, string Tip);

internal sealed partial class MainWindow
{
    private static readonly DataFormat<string> SetlistFormat = DataFormat.CreateStringApplicationFormat("sidmixme-setlist");

    private static readonly (int Seconds, string Text)[] Lengths =
        [(0, "Whole"), (240, "4 minutes at most"), (180, "3 minutes at most"), (120, "2 minutes at most"), (90, "1:30 at most"), (60, "1 minute at most")];

    private Clip? Listed => SetlistBox.SelectedItem is SetlistRow row ? _document.Mix.Setlist.Find(c => c.Id == row.Id) : null;

    private void WireSetlist()
    {
        MakeMixButton.Click += async (_, _) => await MakeMix();
        SortButton.Click += (_, _) => _document.SortSetlist();
        ToMixButton.Click += (_, _) => PutListed();
        DropButton.Click += (_, _) => DropListed();
        SetlistBox.DoubleTapped += (_, _) => PutListed();
        SetlistBox.SelectionChanged += (_, _) => ShowSetlistButtons();
        SetlistBox.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(SetlistBox).Properties.IsRightButtonPressed || (e.Source as Control)?.DataContext is not SetlistRow row)
                return;
            SetlistBox.SelectedItem = row;
            ShowSetlistMenu();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        LengthBox.ItemsSource = Lengths.Select(l => l.Text).ToArray();
        LengthBox.SelectedIndex = Math.Max(0, Array.FindIndex(Lengths, l => l.Seconds == _settings.MostSeconds));
        LengthBox.SelectionChanged += (_, _) => { if (LengthBox.SelectedIndex >= 0) _settings.MostSeconds = Lengths[LengthBox.SelectedIndex].Seconds; };
        MixTempoBox.ItemsSource = new[] { "Each its own, gliding between", "The median of all" };
        MixTempoBox.SelectedIndex = _settings.MedianTempo ? 1 : 0;
        MixTempoBox.SelectionChanged += (_, _) => _settings.MedianTempo = MixTempoBox.SelectedIndex == 1;

        // The same two settings stand beside "Blend in".
        ComboBox[] bars = [BarsBox, MixBarsBox];
        foreach (ComboBox box in bars)
        {
            box.ItemsSource = BarChoices.Select(n => $"{n} bars").ToArray();
            box.SelectedIndex = Math.Max(0, Array.IndexOf(BarChoices, _settings.BlendBars));
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedIndex < 0) return;
                _settings.BlendBars = BarChoices[box.SelectedIndex];
                foreach (ComboBox other in bars) other.SelectedIndex = box.SelectedIndex;
            };
        }
        CheckBox[] basses = [SwapBassBox, MixSwapBassBox];
        foreach (CheckBox box in basses)
        {
            box.IsChecked = _settings.SwapBass;
            box.IsCheckedChanged += (_, _) =>
            {
                _settings.SwapBass = box.IsChecked == true;
                foreach (CheckBox other in basses) other.IsChecked = box.IsChecked;
            };
        }
    }

    /// <summary>What a key does in the setlist.</summary>
    private Action? SetlistAction(Key key, bool control, bool alt) => key switch
    {
        Key.Enter when control => PutListed,
        Key.Enter => ListenToListed,
        Key.Delete or Key.Back => DropListed,
        Key.Up or Key.Down when alt && Listed is { } clip => () => _document.MoveInSetlist(clip.Id, _document.Mix.Setlist.IndexOf(clip) + (key == Key.Up ? -1 : 1)),
        _ => null
    };

    private void AddToSetlist(string file, int? index)
    {
        if (_document.AddToSetlist(file, index) is not { } clip)
            return;
        MarkListed(clip.Id);
        int count = _document.Mix.Setlist.Count;
        Say($"{clip.Title} is in the setlist. {(count == 1 ? "Add some more, then press \"Make the mix\"." : $"{count} tunes; \"Make the mix\" blends them into each other.")}");
    }

    private void MarkListed(string id)
    {
        SetlistBox.SelectedItem = (SetlistBox.ItemsSource as List<SetlistRow>)?.Find(r => r.Id == id);
        if (SetlistBox.SelectedItem is { } row)
            SetlistBox.ScrollIntoView(row);
    }

    private void PutListed()
    {
        if (Listed is { } clip) PutFromSetlist(clip.Id, null, null);
    }

    private void PutFromSetlist(string id, double? start, int? lane)
    {
        bool first = _document.Mix.Clips.Count == 0;
        _document.PutFromSetlist(id, start, lane);
        if (first) Timeline.ZoomToFit();
        else ShowScroll();
    }

    private void DropListed()
    {
        if (Listed is not { } clip)
            return;
        int index = SetlistBox.SelectedIndex;
        _document.RemoveFromSetlist(clip.Id);
        SetlistBox.SelectedIndex = Math.Min(index, SetlistBox.ItemCount - 1);
    }

    private void ListenToListed()
    {
        if (_document.Player.IsAuditioning) _document.Player.Stop();
        else if (Listed is { } clip) _document.Audition(clip.File, clip.Song, clip.Sound);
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
        Item(menu, _document.Player.IsAuditioning ? "Stop" : "Listen", ListenToListed);
        Item(menu, "Add to mix", PutListed);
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
        Item(menu, "Remove", DropListed);
        menu.Open(SetlistBox);
        Menu = menu;
    }

    private void ShowSetlist()
    {
        List<Clip> setlist = _document.Mix.Setlist;
        List<SetlistRow> rows = [.. setlist.Select((c, i) => new SetlistRow(c.Id, $"{i + 1}", c.Title,
            string.Join("  ", new[] { c.Bpm is double bpm ? $"{bpm:F0} BPM" : _document.IsAnalysing(c) ? "…" : "no beat", c.Key, TimelineView.Clock(c.Length, false) }.OfType<string>()),
            $"{c.Title}, {c.Author}{(c.Song > 1 ? $", song {c.Song}" : "")}\n{c.File}"))];
        if (SetlistBox.ItemsSource is not List<SetlistRow> old || !old.SequenceEqual(rows))
        {
            string? marked = (SetlistBox.SelectedItem as SetlistRow)?.Id;
            bool walking = SetlistBox.IsKeyboardFocusWithin;
            SetlistBox.ItemsSource = rows;
            SetlistBox.SelectedItem = rows.Find(r => r.Id == marked);
            if (walking && SetlistBox.SelectedIndex >= 0)
            {
                SetlistBox.UpdateLayout();
                (SetlistBox.ContainerFromIndex(SetlistBox.SelectedIndex) ?? SetlistBox).Focus();
            }
        }
        SetlistEmpty.IsVisible = rows.Count == 0;
        SetlistFacts.Text = rows.Count == 0 ? "" : $"{rows.Count} {(rows.Count == 1 ? "tune" : "tunes")}, {TimelineView.Clock(setlist.Sum(c => c.Length), false)}";
        ShowSetlistButtons();
    }

    private void ShowSetlistButtons()
    {
        int count = _document.Mix.Setlist.Count;
        MakeMixButton.IsEnabled = count > 0;
        SortButton.IsEnabled = count > 2;
        ToMixButton.IsEnabled = DropButton.IsEnabled = SetlistBox.SelectedItem is not null;
    }

    private bool OverSetlist(DragEventArgs e) => new Avalonia.Rect(SetlistPanel.Bounds.Size).Contains(e.GetPosition(SetlistPanel));

    /// <summary>The place in the setlist where something is dropped; for a tune that is moved, its new one.</summary>
    private int SetlistPlace(DragEventArgs e, string? moved = null)
    {
        int count = _document.Mix.Setlist.Count;
        if (!OverSetlist(e))
            return count;
        double y = e.GetPosition(SetlistBox).Y;
        int place = count;
        for (int i = 0; i < count; i++)
        {
            if (SetlistBox.ContainerFromIndex(i) is not { } row || Avalonia.VisualExtensions.TranslatePoint(row, new Avalonia.Point(0, row.Bounds.Height / 2), SetlistBox) is not { } middle || y >= middle.Y)
                continue;
            place = i;
            break;
        }
        int now = moved is null ? -1 : _document.Mix.Setlist.FindIndex(c => c.Id == moved);
        return now >= 0 && now < place ? place - 1 : place;
    }

    private async Task MakeMix()
    {
        if (_export is not null || _document.Mix.Setlist.Count == 0)
        {
            Say(_export is null ? "The setlist is empty. Double-click some tunes on the left first." : "Something else is still running.");
            return;
        }
        _export = new CancellationTokenSource();
        WorkBar.IsVisible = CancelButton.IsVisible = true;
        try
        {
            string done = await _document.MakeMix((what, share) => { Say($"{what}…"); WorkBar.Value = share; }, _export.Token);
            _cursor = 0;
            Timeline.ZoomToFit();
            Say(done);
        }
        catch (OperationCanceledException)
        {
            Say("Stopped. The mix is as it was.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Say($"No mix could be made: {e.Message}");
        }
        finally
        {
            _export.Dispose();
            _export = null;
            WorkBar.IsVisible = CancelButton.IsVisible = false;
        }
    }
}
