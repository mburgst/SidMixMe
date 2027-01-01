using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class Settings
{
    public List<string> FavouriteCommands { get; set; } = [];
    public List<string> RecentCommands { get; set; } = [];
}

internal sealed partial class MainWindow
{
    private sealed record StudioCommand(string Name, string Keys, string Search, Action Run, string? Reason);

    private IEnumerable<StudioCommand> Commands()
    {
        Clip? c = _document.Selected;
        bool timeline = _document.Mix.Clips.Count > 0;
        bool setlist = _document.Mix.Setlist.Count > 0;
        string? needClip = c == null ? "Choose a tune on the timeline first." : null;
        string? playable = timeline ? null : "Add a tune to the timeline first.";
        string? canEdit = needClip ?? (Blend.Protected(_document.Mix).Contains(c!)
            ? "Unlock the tune or its transition first." : null);
        string? needList = setlist ? null : "Add tunes to your setlist first.";
        if (!setlist && !timeline)
            yield return new("Add SID files", "Ctrl+I", "first import laden", () => _ = PickSids(), null);
        if (!timeline && setlist)
            yield return new("Make the mix", "Ctrl+M", "automix start", () => _ = MakeMix(), null);
        yield return new("Browse & mix", "Ctrl+Shift+B", "playlist crates sort collection library", () => BrowseBatch(), null);
        yield return new("Collections and ratings", "Ctrl+Shift+F", "library tags stars notes", () => Collections(TuneList.SelectedItem as TuneItem), null);
        yield return new("Tune filters", "", "playlist bpm key", ShowFilters, null);
        yield return new("Workspace…", "F6", "guided setup expert layout favourites beginner Einstieg", ShowWorkspace, null);
        yield return new("Find in setlist", "Ctrl+F", "setlist duplicates search filters suchen Dubletten", FindListed, needList);
        yield return new("Manage setlists…", "", "setlist playlist import export M3U8 CSV JSON", ManageSetlists, null);
        yield return new("DJ style editor…", "", "dj performance classic club creative style Stil", ShowDjEditor, playable);
        yield return new("Open studio draft…", "", "draft recovery open Entwurf", OpenStudioDraft, null);
        yield return new("Tempo overview…", "Ctrl+Shift+T", "bpm slower faster entry main exit Tempoübersicht", ShowTempoOverview, playable);
        yield return new("DJ overview", "", "navigator samples ducking Must Play DJ Übersicht", () => Navigator.Switch(NavigatorMode.DJ), playable);
        yield return new("Audio Check · measure whole mix…", "", "navigator limiter silence audio analysis Pegel Stille", MeasureNavigator, playable);
        yield return new("Guided audio check…", "", "navigator limiter silence warnings audio review Pegel Stille prüfen", GuidedAudioCheck, playable);
        yield return new("Playback events…", "", "buffer underrun audio dropout Puffer Aussetzer", () => ShowPlaybackEvents(this), null);
        yield return new("Quick Mix", "Ctrl+Alt+M", "quick preview sofort schnell", () => _ = MakeMix(quick: true), needList);
        yield return new("Mix studio…", "", "draft preview compare blind Zielzeit Entwurf Vorhören", () => _ = MakeMix(studio: true), needList);
        yield return new("Optimize mix", "", "analyse refine verbessern", () => _ = MakeMix(optimize: true), needList ?? playable);
        yield return new("Optimize warnings only…", "", "select transitions problems", () => _ = MakeMix(warningsOnly: true),
            needList ?? (_document.Mix.Decks.Skip(1).Any() ? null : "Make a mix of two or more tunes first."));
        yield return new("Best order", "", "sort playlist", () => _ = MakeMix(true), needList);
        yield return new("Energy goal", "", "order setlist", ChooseEnergy, null);
        yield return new("Must Play…", "", "setlist highlight protect range", () => { if (Listed is { } c) ShowHighlights(c); },
            Listed == null ? "Select a setlist tune first." : null);
        if (timeline || !setlist)
            yield return new("Make or update mix", "Ctrl+M", "automix setlist", () => _ = MakeMix(), needList);
        yield return new("Review transitions", "Ctrl+T", "bass swap conflict overlap handover", ShowTransitions, playable);
        yield return new("DJ transition assistant", "", "Übergangsassistent Übergang vergleichen Doppelloop Filter Sweep A/B",
            AssistTransition, _document.Mix.Decks.Skip(1).Any() ? null : "Add two tunes to the timeline first.");
        yield return new("Record automation", "Ctrl+Shift+R", "live volume tempo bass filter latch write", () => RecordMoves(c, _cursor), canEdit);
        yield return new("Automation patterns", "Ctrl+Shift+A", "curves effects bypass", () => ShowPatternEditor(c!, _cursor), needClip);
        yield return new("Voice roles", "Ctrl+Shift+U", "SID bass drums melody arpeggio solo mute Stimmen Rollen", () => EditVoiceRoles(c!, _cursor), needClip);
        yield return new("Edit DJ sample", "", "voice bars loop replace A/B Sample ändern", () => EditDjSample(c!), c?.Sample == null ? "Choose a DJ sample first." : canEdit);
        yield return new("DJ sample library", "", "favorites ratings sample library Samples Favoriten", ShowSamples, null);
        yield return new("Save voice to library", "", "collect DJ sample Stimme speichern", () => CaptureSample(c!, _cursor), needClip);
        yield return new("Loop assistant", "Shift+L", "seam pcm repeat", () => LoopAssistant(c!, _cursor), canEdit);
        yield return new("Set or remove loop", "L", "repeat 4 bars", () => _document.ToggleLoop(c!, _cursor, Timeline.SnapToBeat, Timeline.Voice), canEdit);
        yield return new("Tempo assistant", "", "bpm glide median drift", () => TempoAssistant(c!), needClip);
        yield return new("Reset original tempo", "R", "bpm zurücksetzen", () => _document.ResetTempo(c!), needClip);
        yield return new("Reset all tempos", "Shift+R", "original bpm", () => ResetProjectTempo(false),
            AllTemposButton.IsEnabled ? null : "No tempo change to reset.");
        yield return new("Remove tempo changes from all tunes", "", "tempo glides reset clear BPM",
            () => ResetProjectTempo(true), playable);
        yield return new("Beat grid and cues", "", "tap hot cue tempo", () => EditGrid(c!), needClip);
        yield return new("Chip sound", "E", "sid voices engine filter", () => ShowSound(c!), needClip);
        yield return new("Markers and range", "Ctrl+Shift+M", "selection loop chapter", ShowRanges, playable);
        yield return new("Mix variants", "Ctrl+Shift+V", "versions snapshots compare", ShowVariants, null);
        yield return new("Edit history", "Ctrl+H", "undo redo", ShowHistory, null);
        yield return new("Export audio or project", "Ctrl+E", "wav flac mp3 package 7z", () => _ = Export(),
            _document.Mix.ProjectTunes.Any() ? null : "Add a tune to the setlist or timeline first.");
        yield return new("Export queue", "Ctrl+Shift+E", "resume verify retry", ShowQueue, null);
        yield return new("Audio and cache", "", "headphones playback output device clear", ShowAudio, null);
        yield return new("Recent projects", "Ctrl+Shift+O", "open repair recovery", ShowRecent, null);
        yield return new("Save project", "Ctrl+S", "file speichern", () => _ = Save(false), null);
        yield return new("Open project", "Ctrl+O", "file 7z öffnen", () => _ = Open(), null);
        if (timeline || setlist)
            yield return new("Add SID files", "Ctrl+I", "import laden", () => _ = PickSids(), null);
        foreach (var preset in AutomationPattern.BuiltIns.Concat(AutomationPattern.More))
            yield return new(preset.Name, "", $"pattern {preset.Lane} effects", () => ShowPatternEditor(c!, _cursor, preset), needClip);
    }

    private async void ShowCommands()
    {
        if (_document.IsEditing) { Say("Finish the current edit first."); return; }
        var dialog = PanelWindow("Find a command", 520);
        var search = new TextBox { Name = "CommandQuery", PlaceholderText = "Type a command, e.g. loop, voice or tempo" };
        var list = new ListBox { Name = "CommandChoices", Height = 228 };
        var reason = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 32 };
        var run = new Button { Content = "Run", IsDefault = true };
        var pin = new Button { Name = "CommandStar" };
        var favourites = _settings.FavouriteCommands ??= [];
        var recent = _settings.RecentCommands ??= [];
        var commands = Commands().ToArray();
        StudioCommand[] shown = [];
        StudioCommand? Selected() => (uint)list.SelectedIndex < shown.Length ? shown[list.SelectedIndex] : null;
        void Status()
        {
            var c = Selected();
            pin.IsEnabled = c != null;
            pin.Content = c != null && favourites.Contains(c.Name) ? "Unstar" : "Star";
            run.IsEnabled = c is { Reason: null };
            reason.Text = c is null ? "No command found." : c.Reason ??
                "↑ ↓ to choose   ·   Enter to run   ·   Esc to close";
        }
        void Find(StudioCommand? keep = null)
        {
            var words = (search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            shown = [.. commands.Where(c => words.All(w => $"{c.Name} {c.Search} {c.Keys}".Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(c => favourites.Contains(c.Name))
                .ThenBy(c => c.Reason != null)
                .ThenBy(c => { int i = recent.IndexOf(c.Name); return i >= 0 ? i : int.MaxValue; })];
            string Star(StudioCommand c) => favourites.IndexOf(c.Name) switch
            {
                >= 0 and < 6 => $"★ Ctrl+Shift+F{favourites.IndexOf(c.Name)+5}   ",
                >= 6 => "★ ",
                _ => ""
            };
            list.ItemsSource = shown.Select(c => $"{Star(c)}{c.Name}   {c.Keys}{(c.Reason == null ? "" : "   ·   unavailable")}").ToArray();
            list.SelectedIndex = shown.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(shown, keep));
            Status();
        }
        StudioCommand? chosen = null;
        void Execute()
        {
            if (Selected() is not { Reason: null } action) return;
            chosen = action;
            recent.Remove(action.Name);
            recent.Insert(0, action.Name);
            if (recent.Count > 10) recent.RemoveRange(10, recent.Count - 10);
            dialog.Close();
        }
        pin.Click += (_, _) =>
        {
            if (Selected() is not { } c) return;
            if (!favourites.Remove(c.Name)) favourites.Add(c.Name);
            Find(c);
        };
        run.Click += (_, _) => Execute();
        list.DoubleTapped += (_, _) => Execute();
        list.SelectionChanged += (_, _) => Status();
        search.TextChanged += (_, _) => Find();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Execute();
            else if (e.Key is Key.Up or Key.Down && shown.Length > 0)
            {
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, shown.Length - 1);
                list.ScrollIntoView(list.SelectedIndex);
            }
            else return;
            e.Handled = true;
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(14), Spacing = 8, Children = { search, list, reason, DialogButtons(dialog, "Close", pin, run) }
        } };
        dialog.Opened += (_, _) => search.Focus();
        Find();
        await dialog.ShowDialog(this);
        _settings.Save();
        chosen?.Run();
    }
}
