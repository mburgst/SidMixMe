using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class MainWindow
{
    private static readonly DataFormat<string> SampleFormat = DataFormat.CreateStringApplicationFormat("sidmixme-sample");
    private Window? _samples;
    private Action<string?>? _refreshSamples;
    private Action<LibrarySample, double>? _sampleDrop;

    private sealed record SampleRow(LibrarySample Entry)
    {
        public override string ToString() => $"{(Entry.Favourite ? "★ " : "")}{Entry.Name}   ·   {Entry.Role}   ·   V{Entry.Voice}   ·   " +
            $"{Entry.Bpm:0.#} BPM   ·   {Entry.Key ?? "—"}   ·   {Entry.Period:0.##} s" +
            (Entry.Rating > 0 ? $"   ·   {Entry.Rating}/5" : "");
    }

    private static ComboBox SamplePicker(string name, string[] items, double width, int index = 0) => new()
        { Name = name, ItemsSource = items, Width = width, SelectedIndex = index };
    private static StackPanel SampleLine(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var control in controls)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(control);
        }
        return row;
    }

    internal async void CaptureSample(Clip clip, double seconds)
    {
        if (_document.IsEditing || !_document.Mix.Clips.Contains(clip)) return;
        var dialog = PanelWindow("Save DJ sample", 480);
        var position = MixDocument.PositionIn(clip, seconds) ?? clip.In;
        var name = new TextBox { Name = "BookmarkName", MaxLength = 80, Text = clip.Title[..Math.Min(clip.Title.Length, 80)] };
        var original = DjMix.SampleInfo(clip);
        int track = Timeline.Voice;
        int n = clip.Sample != null ? original.Voice - 1 : track < 0 || track % 4 == 3 ? 0 : track - track / 4;
        var voice = SamplePicker("BookmarkVoice", [.. Enumerable.Range(1, clip.OscillatorCount).Select(i => $"V{i}")],
            76, Math.Clamp(n, 0, Math.Max(0, clip.OscillatorCount - 1)));
        var role = SamplePicker("BookmarkCategory", Enum.GetNames<VoiceRole>(), 128);
        var length = SamplePicker("BookmarkLength", clip.Sample == null
            ? ["½ bar", "¾ bar", "1 bar", "1½ bars", "2 bars"] : [$"{original.Length:0.##} s"], 100, clip.Sample == null ? 2 : 0);
        length.IsEnabled = voice.IsEnabled = clip.Sample == null;
        var favourite = new CheckBox { Content = "Favourite" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text =
            $"Source at {TimelineView.Clock(clip.ToTune(position), true)} · aligned to the bar. The SID stays in its current folder." };
        void Detect()
        {
            var map = clip.RoleMap ?? VoiceMap.Detect(clip);
            var region = map?.Regions[map.IndexAt(clip.ToTune(position))];
            var roles = Enum.GetValues<VoiceRole>();
            var guessed = roles.FirstOrDefault(r => clip.Sample != null && clip.Title.EndsWith($"/ {r} V{original.Voice}", StringComparison.Ordinal)
                || clip.Sample == null && region?.Number(r) == voice.SelectedIndex + 1, VoiceRole.Drums);
            role.SelectedIndex = (int)guessed;
        }
        Detect();
        voice.SelectionChanged += (_, _) => Detect();
        var save = new Button { Content = "Save sample" };
        save.Click += (_, _) =>
        {
            try
            {
                double[] bars = [0.5, 0.75, 1, 1.5, 2];
                var entry = DjMix.Capture(clip, voice.SelectedIndex + 1, (VoiceRole)role.SelectedIndex, position,
                    bars[length.SelectedIndex], name.Text ?? "") with { Favourite = favourite.IsChecked == true };
                _settings.Samples.Add(entry);
                _settings.Save();
                _refreshSamples?.Invoke(entry.Id);
                dialog.Close();
                Say($"Saved {entry.Name} in DJ sample library.");
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or InvalidDataException) { status.Text = e.Message; }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                new TextBlock { Text = "Sample name" }, name,
                SampleLine(voice, role, length, favourite), status, DialogButtons(dialog, "Cancel", save)
            }
        }};
        await dialog.ShowDialog(_samples ?? this);
    }

    private void DropLibrarySample(LibrarySample entry, double start) => _sampleDrop?.Invoke(entry, start);

    internal void ShowSamples()
    {
        if (_samples != null) { _samples.Activate(); return; }
        var dialog = _samples = PanelWindow("DJ sample library", 650);
        var session = new DraftLoop(_document);
        var search = new TextBox { PlaceholderText = "Find by name or file", Width = 180 };
        var filter = SamplePicker("LibraryFilter", ["All categories", .. Enum.GetNames<VoiceRole>()], 146);
        var favourites = new CheckBox { Content = "Favourites" };
        var capture = new Button { Content = "Save voice…" };
        var list = new ListBox { Name = "LibrarySamples", Height = 122 };
        var name = new TextBox { Width = 162, MaxLength = 80, PlaceholderText = "Name" };
        var role = SamplePicker("LibraryRole", Enum.GetNames<VoiceRole>(), 124);
        var rating = SamplePicker("LibraryRating", ["Rate", "1/5", "2/5", "3/5", "4/5", "5/5"], 82);
        var favourite = new CheckBox { Content = "Favourite" };
        var update = new Button { Content = "Update" };
        var remove = new Button { Content = "Remove" };
        var preview = new Button { Content = "Solo" };
        var tempo = new Button { Content = "At BPM" };
        ToolTip.SetTip(tempo, "Hear just this voice at the current playhead tempo.");
        var listen = new Button { Content = "In mix" };
        var stop = new Button { Content = "Stop" };
        var plays = SamplePicker("LibraryPlays", [.. Enumerable.Range(2, 7).Select(i => $"× {i}")], 80, 2);
        var insert = new Button { Content = "Insert" };
        ToolTip.SetTip(insert, "Insert at the playhead on lane 3.");
        var hint = new TextBlock { MinHeight = 38, TextWrapping = TextWrapping.Wrap };
        var source = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var options = _document.Options;
        var automatic = new CheckBox { Name = "UseLibrary", Content = "Include library in DJ Mix", IsChecked = _settings.UseLibrarySamples };
        SampleIntensity[] modes = [SampleIntensity.Subtle, SampleIntensity.Balanced, SampleIntensity.Creative];
        var intensity = SamplePicker("LibraryIntensity", [.. modes.Select(m => m.ToString())], 128, Array.IndexOf(modes, options.Intensity));
        var gap = new TextBox { Name = "LibraryGap", Width = 60, Text = options.SampleGap.ToString(), MaxLength = 3 };
        var apply = new Button { Content = "Apply" };
        session.Status = message => hint.Text = message;
        LibrarySample? Selected() => (list.SelectedItem as SampleRow)?.Entry;
        void SelectEntry()
        {
            session.Stop();
            var entry = Selected();
            foreach (var control in new Control[] { name, role, rating, favourite, update, remove, preview, tempo, listen, insert })
                control.IsEnabled = entry != null;
            name.Text = entry?.Name ?? "";
            role.SelectedIndex = (int)(entry?.Role ?? VoiceRole.Drums);
            rating.SelectedIndex = entry?.Rating ?? 0;
            favourite.IsChecked = entry?.Favourite ?? false;
            source.Text = entry is null ? "Choose a tune on the timeline and save a voice to get started."
                : $"{Path.GetFileName(entry.File)} · #{entry.Song} · {TimelineView.Clock(entry.From, true)}";
            ToolTip.SetTip(source, entry?.File);
            hint.Text = entry == null ? "Use Save voice or right-click a tune and open Trim, loop and cues."
                : "Drag a sample onto the timeline to insert on lane 3. In mix previews the loop at the playhead.";
        }
        void Refresh(string? id = null)
        {
            id ??= Selected()?.Id;
            var query = search.Text?.Trim() ?? "";
            var rows = _settings.Samples.Where(e => (filter.SelectedIndex == 0 || filter.SelectedIndex == (int)e.Role + 1)
                && (favourites.IsChecked != true || e.Favourite) && (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(e.File).Contains(query, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(e => e.Favourite).ThenByDescending(e => e.Rating).ThenBy(e => e.Name)
                .Select(e => new SampleRow(e)).ToArray();
            list.ItemsSource = rows;
            if (rows.Length > 0)
            {
                list.SelectedIndex = Math.Max(0, Array.FindIndex(rows, r => r.Entry.Id == id));
                list.ScrollIntoView(list.SelectedIndex);
            }
            SelectEntry();
        }
        _refreshSamples = id =>
        {
            filter.SelectedIndex = 0;
            search.Text = "";
            favourites.IsChecked = false;
            Refresh(id);
        };
        search.TextChanged += (_, _) => Refresh();
        filter.SelectionChanged += (_, _) => Refresh();
        favourites.IsCheckedChanged += (_, _) => Refresh();
        list.SelectionChanged += (_, _) => SelectEntry();
        capture.Click += (_, _) =>
        {
            if (_document.Selected is not { } clip) { hint.Text = "Select a tune on the timeline first."; return; }
            session.Stop();
            CaptureSample(clip, _cursor);
        };
        update.Click += (_, _) =>
        {
            if (Selected() is not { } e) return;
            var changed = e with { Name = name.Text?.Trim() ?? "", Role = (VoiceRole)role.SelectedIndex,
                Favourite = favourite.IsChecked == true, Rating = rating.SelectedIndex };
            if (!changed.Valid) { hint.Text = "Give this sample a name."; return; }
            _settings.Samples[_settings.Samples.IndexOf(e)] = changed;
            _settings.Save();
            Refresh(e.Id);
        };
        remove.Click += (_, _) =>
        {
            if (Selected() is not { } entry) return;
            _settings.Samples.Remove(entry);
            _settings.Save();
            Refresh();
            hint.Text = "Bookmark removed. The original SID and timeline clips remain available.";
        };
        void Use(LibrarySample entry, double at, bool commit = false, bool solo = false, bool followTempo = false)
        {
            if (_document.IsEditing) return;
            session.Stop();
            if (LibrarySample.Available([entry], default).Length == 0)
            {
                hint.Text = "The SID has moved or changed. Restore the original file or save a new bookmark.";
                return;
            }
            try
            {
                var mix = _document.Mix;
                if (solo || followTempo)
                {
                    var voice = followTempo ? DjMix.SampleAtTempo(mix, entry, at, _document.Options.MaxTempoPercent)
                        : DjMix.SampleSource(entry);
                    session.Start(new Mix { Clips = [voice] }, 0, MixPlan.EndOf(voice));
                    return;
                }
                var sample = DjMix.PlaceLibrarySample(mix, entry, at, plays.SelectedIndex + 2, _document.Options.MaxTempoPercent);
                if (!commit)
                {
                    session.Start(new Mix { Gain = mix.Gain, Clips = [.. mix.Clips, sample] }, sample.Start, MixPlan.EndOf(sample));
                    return;
                }
                _document.Edit(() => mix.Clips.Add(sample), "Insert DJ sample");
                _document.Select(sample);
                Timeline.Reveal(sample);
                dialog.Close();
            }
            catch (InvalidOperationException ex) { hint.Text = ex.Message; }
        }
        preview.Click += (_, _) => { if (Selected() is { } e) Use(e, _cursor, solo: true); };
        tempo.Click += (_, _) => { if (Selected() is { } e) Use(e, _cursor, followTempo: true); };
        listen.Click += (_, _) => { if (Selected() is { } e) Use(e, _cursor); };
        stop.Click += (_, _) => session.Stop();
        insert.Click += (_, _) => { if (Selected() is { } e) Use(e, _cursor, true); };
        _sampleDrop = (entry, at) => Use(entry, at, true);
        WireSampleDrag(list);
        apply.Click += (_, _) =>
        {
            if (_document.IsEditing) return;
            if (!int.TryParse(gap.Text, out int seconds) || seconds is < 0 or > 600)
            { hint.Text = "Use 0 for automatic spacing or enter 1 to 600 seconds."; return; }
            _settings.UseLibrarySamples = automatic.IsChecked == true;
            _document.SetOptions(_document.Options with { Intensity = modes[intensity.SelectedIndex], SampleGap = seconds });
            _settings.Save();
            hint.Text = "Saved for the next DJ Mix. Choose DJ Mix in the setlist options to use these settings.";
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children =
            {
                SampleLine(search, filter, favourites, capture), list, source,
                SampleLine(name, role, rating, favourite, update),
                SampleLine(preview, tempo, listen, stop, plays, insert, remove), hint,
                new TextBlock { Text = "Automatic samples   ·   Minimum gap in seconds (0 = automatic)", FontWeight = FontWeight.SemiBold },
                SampleLine(automatic, intensity, gap, apply), DialogButtons(dialog, "Close")
            }
        }};
        dialog.Closed += (_, _) =>
        {
            session.Dispose();
            _samples = null;
            _refreshSamples = null;
            _sampleDrop = null;
        };
        Refresh();
        dialog.Show(this);
    }

    private void WireSampleDrag(ListBox list)
    {
        (PointerPressedEventArgs Press, Point At, string Id)? pressed = null;
        list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            pressed = (e.Source as Control)?.DataContext is SampleRow row ? (e, e.GetPosition(list), row.Entry.Id) : null;
        }, RoutingStrategies.Tunnel);
        list.AddHandler(PointerReleasedEvent, (_, _) => pressed = null, RoutingStrategies.Tunnel);
        list.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (pressed is not { } start || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
            var moved = e.GetPosition(list) - start.At;
            if (Math.Abs(moved.X) + Math.Abs(moved.Y) < 8) return;
            pressed = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(SampleFormat, start.Id));
            try { await StartDrag(start.Press, data); }
            finally { Timeline.ShowDrop(null); }
        }, RoutingStrategies.Tunnel);
    }
}
