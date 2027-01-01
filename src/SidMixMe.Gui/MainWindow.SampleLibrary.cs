using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Audio;
using SidMixMe.Library;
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
    private static TextBox SampleCollection() => new()
        { Name = "SampleCollection", Width = 160, MaxLength = 60, PlaceholderText = "Collection" };
    private static TextBox SampleTags() => new()
        { Name = "SampleTags", Width = 270, MaxLength = 240, PlaceholderText = "Tags, separated by commas" };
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
        var collection = SampleCollection();
        var tags = SampleTags();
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
                    bars[length.SelectedIndex], name.Text ?? "") with { Favourite = favourite.IsChecked == true,
                        Collection = collection.Text?.Trim() ?? "", Tags = tags.Text?.Trim() ?? "" };
                if (!entry.Valid) throw new InvalidDataException("Check the collection and tags.");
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
                SampleLine(voice, role, length, favourite), SampleLine(collection, tags),
                status, DialogButtons(dialog, "Cancel", save)
            }
        }};
        await dialog.ShowDialog(_samples ?? this);
    }

    private void DropLibrarySample(LibrarySample entry, double start) => _sampleDrop?.Invoke(entry, start);

    internal void ShowSamples()
    {
        if (_samples != null) { _samples.Activate(); return; }
        var dialog = _samples = PanelWindow("DJ sample library", 720);
        var session = new DraftLoop(_document);
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        CancellationTokenSource? active = null;
        var wave = new SampleWave(_document.Stems);
        var collection = SampleCollection();
        var tags = SampleTags();
        var collections = SamplePicker("LibraryCollections", ["All collections"], 160);
        var sort = SamplePicker("LibrarySort", ["Favourite first", "Name", "BPM", "Key", "Rating", "Most used"], 145);
        var projects = new Button { Content = "Projects…" };
        var repair = new Button { Content = "Repair…" };
        var import = new Button { Content = "Import…" };
        var export = new Button { Content = "Export…" };
        ToolTip.SetTip(export, "Pack the entire library and original SID files in a 7z archive.");
        ToolTip.SetTip(repair, "Check all sources and relink exact matches from your folders.");
        var search = new TextBox { Name = "SampleSearch", PlaceholderText = "Name, file or tags", Width = 175 };
        var filter = SamplePicker("LibraryFilter", ["All categories", .. Enum.GetNames<VoiceRole>()], 146);
        var favourites = new CheckBox { Content = "Favourites" };
        var capture = new Button { Content = "Save voice…" };
        var list = new ListBox { Name = "LibrarySamples", Height = 98 };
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
        var source = new TextBlock { Width = 442, TextTrimming = TextTrimming.CharacterEllipsis };
        var usage = new SampleUsage();
        string? usageFolder = null;
        void SetCount() => projects.Content = list.SelectedItem is SampleRow row ? $"Projects ({usage.Count(row.Entry)})…" : "Projects…";
        int selection = 0;
        bool updatingCollections = false;
        var options = _document.Options;
        var automatic = new CheckBox { Name = "UseLibrary", Content = "Include library in DJ Mix", IsChecked = _settings.UseLibrarySamples };
        SampleIntensity[] modes = [SampleIntensity.Subtle, SampleIntensity.Balanced, SampleIntensity.Creative];
        var intensity = SamplePicker("LibraryIntensity", [.. modes.Select(m => m.ToString())], 128, Array.IndexOf(modes, options.Intensity));
        var gap = new TextBox { Name = "LibraryGap", Width = 60, Text = options.SampleGap.ToString(), MaxLength = 3 };
        var apply = new Button { Content = "Apply" };
        session.Status = message => hint.Text = message;
        LibrarySample? Selected() => (list.SelectedItem as SampleRow)?.Entry;
        async void SelectEntry()
        {
            int current = ++selection;
            session.Stop();
            wave.Show(null);
            var entry = Selected();
            SetCount();
            foreach (var control in new Control[] { name, role, rating, favourite, update, remove, preview, tempo, listen, insert, collection, tags, projects })
                control.IsEnabled = entry != null;
            name.Text = entry?.Name ?? "";
            collection.Text = entry?.Collection ?? "";
            tags.Text = entry?.Tags ?? "";
            role.SelectedIndex = (int)(entry?.Role ?? VoiceRole.Drums);
            rating.SelectedIndex = entry?.Rating ?? 0;
            favourite.IsChecked = entry?.Favourite ?? false;
            source.Text = entry is null ? "Choose a tune on the timeline and save a voice to get started."
                : $"{Path.GetFileName(entry.File)} · #{entry.Song} · {TimelineView.Clock(entry.From, true)}";
            ToolTip.SetTip(source, entry?.File);
            hint.Text = entry == null ? "Use Save voice or right-click a tune and open Trim, loop and cues."
                : "Drag a sample onto the timeline to insert on lane 3. In mix previews the loop at the playhead.";
            source.Foreground = Brush.Parse(Colours.Text);
            if (entry == null) return;
            try
            {
                await Task.Delay(80, token);
                if (current != selection) return;
                bool found = await Task.Run(() => LibrarySample.Available([entry], token).Length == 1, token);
                if (current != selection || token.IsCancellationRequested) return;
                if (found) wave.Show(entry);
                else
                {
                    source.Text = $"Missing or changed SID · Repair…   {Path.GetFileName(entry.File)}";
                    source.Foreground = Brush.Parse(Colours.Warning);
                    preview.IsEnabled = tempo.IsEnabled = listen.IsEnabled = insert.IsEnabled = false;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
        void ReloadCollections(string? selected = null)
        {
            updatingCollections = true;
            string[] names = ["All collections", .. _settings.Samples.Select(e => e.Collection).Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
            collections.ItemsSource = names;
            collections.SelectedIndex = Math.Max(0, Array.FindIndex(names, s => s.Equals(selected, StringComparison.OrdinalIgnoreCase)));
            updatingCollections = false;
        }
        void Refresh(string? id = null)
        {
            id ??= Selected()?.Id;
            var query = search.Text?.Trim() ?? "";
            var matches = _settings.Samples.Where(e => (filter.SelectedIndex == 0 || filter.SelectedIndex == (int)e.Role + 1)
                && (collections.SelectedIndex <= 0 || e.Collection.Equals(collections.SelectedItem as string, StringComparison.OrdinalIgnoreCase))
                && (favourites.IsChecked != true || e.Favourite) && (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.Tags.Contains(query, StringComparison.OrdinalIgnoreCase) || e.Collection.Contains(query, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(e.File).Contains(query, StringComparison.OrdinalIgnoreCase)));
            var ordered = sort.SelectedIndex switch
            {
                1 => matches.OrderBy(e => e.Name),
                2 => matches.OrderBy(e => e.Bpm),
                3 => matches.OrderBy(e => e.Key ?? "—"),
                4 => matches.OrderByDescending(e => e.Rating),
                5 => matches.OrderByDescending(usage.Count),
                _ => matches.OrderByDescending(e => e.Favourite).ThenByDescending(e => e.Rating)
            };
            var rows = ordered.ThenBy(e => e.Name).Select(e => new SampleRow(e)).ToArray();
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
            ReloadCollections();
            filter.SelectedIndex = 0;
            search.Text = "";
            favourites.IsChecked = false;
            Refresh(id);
        };
        search.TextChanged += (_, _) => Refresh();
        collections.SelectionChanged += (_, _) => { if (!updatingCollections) Refresh(); };
        sort.SelectionChanged += (_, _) => Refresh();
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
                Favourite = favourite.IsChecked == true, Rating = rating.SelectedIndex,
                Collection = collection.Text?.Trim() ?? "", Tags = tags.Text?.Trim() ?? "" };
            if (!changed.Valid) { hint.Text = "Give this sample a name."; return; }
            _settings.Samples[_settings.Samples.IndexOf(e)] = changed;
            _settings.Save();
            ReloadCollections(collections.SelectedIndex > 0 ? changed.Collection : null);
            Refresh(e.Id);
        };
        remove.Click += (_, _) =>
        {
            if (Selected() is not { } entry) return;
            _settings.Samples.Remove(entry);
            _settings.Save();
            ReloadCollections(collections.SelectedItem as string);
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
        stop.Click += (_, _) => { session.Stop(); active?.Cancel(); };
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
        async Task Run(Func<CancellationToken, Task> action)
        {
            if (active != null) return;
            using var work = active = CancellationTokenSource.CreateLinkedTokenSource(token);
            session.Stop();
            import.IsEnabled = export.IsEnabled = repair.IsEnabled = false;
            stop.Content = "Cancel";
            try { await action(work.Token); }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { hint.Text = "Cancelled."; }
            catch (Exception ex) { hint.Text = ex.Message; }
            finally
            {
                active = null;
                stop.Content = "Stop";
                import.IsEnabled = export.IsEnabled = repair.IsEnabled = true;
            }
        }
        async Task CountUses(string? folder, CancellationToken cancel)
        {
            var clips = _document.Mix.ProjectTunes.Where(c => c.Sample != null).Select(c => c.Copy()).ToArray();
            string? path = _document.FilePath;
            string[] recent = [.. _settings.Recent];
            usage = await Task.Run(() => SampleUsage.Read(clips, path, recent, folder, cancel), cancel);
            cancel.ThrowIfCancellationRequested();
            usageFolder = folder;
            if (sort.SelectedIndex == 5 && !session.Active && list.ItemCount > 1) Refresh();
            SetCount();
        }
        projects.Click += async (_, _) => await Run(async cancel =>
        {
            if (Selected() is not { } entry) return;
            await CountUses(usageFolder, cancel);
            while (await SampleProjects(dialog, usage, entry) is { } folder)
            {
                hint.Text = "Counting sample uses…";
                await CountUses(folder, cancel);
                hint.Text = "Usage includes the selected project folder.";
            }
        });
        repair.Click += async (_, _) => await Run(async cancel =>
        {
            var entries = _settings.Samples.ToArray();
            var roots = new List<string>(_settings.Folders);
            if (_settings.HvscFolder is { } hvsc) roots.Add(hvsc);
            hint.Text = "Checking SID files…";
            int repaired = 0;
            while (true)
            {
                var fixedEntries = await Task.Run(() => LibrarySample.Repair(entries, roots, cancel), cancel);
                cancel.ThrowIfCancellationRequested();
                foreach (var e in fixedEntries)
                {
                    int i = _settings.Samples.FindIndex(s => s.Id == e.Id && s.Md5 == e.Md5);
                    if (i < 0) continue;
                    _settings.Samples[i] = _settings.Samples[i] with { File = e.File };
                    repaired++;
                }
                if (fixedEntries.Length > 0) _settings.Save();
                entries = _settings.Samples.ToArray();
                Refresh();
                int missing = entries.Length - (await Task.Run(() => LibrarySample.Available(entries, cancel), cancel)).Length;
                cancel.ThrowIfCancellationRequested();
                hint.Text = $"Relinked {repaired} samples · {missing} missing or changed.";
                if (missing == 0 || await SampleFolder(dialog) is not { } folder) break;
                roots = [folder];
            }
        });
        async Task Pack(bool read, CancellationToken cancel)
        {
            var result = await SampleArchiveAction(dialog, read, cancel);
            if (result.New.Length > 0)
            {
                _settings.Samples.AddRange(result.New);
                _settings.Save();
                _refreshSamples?.Invoke(result.New[0].Id);
            }
            hint.Text = result.Message;
        }
        import.Click += async (_, _) => await Run(c => Pack(true, c));
        export.Click += async (_, _) => await Run(c => Pack(false, c));
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(12), Spacing = 6, Children =
            {
                SampleLine(search, filter, favourites, capture, sort),
                SampleLine(collections, projects, repair, import, export),
                list, SampleLine(source, wave),
                SampleLine(name, role, rating, favourite, update),
                SampleLine(collection, tags),
                SampleLine(preview, tempo, listen, stop, plays, insert, remove), hint,
                new TextBlock { Text = "Automatic samples   ·   Minimum gap in seconds (0 = automatic)", FontWeight = FontWeight.SemiBold },
                SampleLine(automatic, intensity, gap, apply), DialogButtons(dialog, "Close")
            }
        }};
        dialog.Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            wave.Show(null);
            session.Dispose();
            _samples = null;
            _refreshSamples = null;
            _sampleDrop = null;
        };
        ReloadCollections();
        Refresh();
        dialog.Show(this);
        async Task InitialCount()
        {
            try { await CountUses(null, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { hint.Text = ex.Message; }
        }
        _ = InitialCount();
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
