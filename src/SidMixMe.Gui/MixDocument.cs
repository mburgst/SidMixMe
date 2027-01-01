using Avalonia.Threading;
using System.Runtime.CompilerServices;
using SidMixMe.Audio;
using SidMixMe.Files;
using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

/// <summary>The open mix with its selection, undo and sound. Used on the UI thread only.</summary>
internal sealed partial class MixDocument : IDisposable
{
    private const double DefaultSeconds = 180;

    private readonly Settings _settings;
    private readonly C64Roms _roms;
    internal EditHistory History { get; } = new();
    private string _action = "";
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly CancellationTokenSource _closing = new();
    private string? _before;
    private string _saved;
    private string? _snapshot;
    private long _revision;
    internal string Snapshot => _snapshot ??= Mix.ToJson();

    public MixDocument(Settings settings)
    {
        _settings = settings;
        _roms = FindRoms();
        Stems = new StemService(_roms, Player.SampleRate, (long)settings.CacheGiB << 30);
        Stems.Budget.Follow(Player, null);
        Mix.Options = settings.Defaults;
        _saved = Snapshot;
        // A rendering takes a while, so it waits until the last change has settled.
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Player.Plan = MixPlan.FromSounds(Mix, Stems.Prepare(Mix.Clips, preview: false, keep: true));
            Changed?.Invoke();
        };
        Facts = new TuneFacts(Stems, (data, song) => SongLength(settings, data, song), _closing.Token);
        Facts.SavedBpm = (hash, song) => settings.Grids.GetValueOrDefault(SavedGrid.Key(hash, song))?.Bpm;
        // The first tune would otherwise wait for the list of lengths to be read, and for
        // everything that .NET prepares when it is used for the first time.
        Task.Run(() =>
        {
            SongLength(settings, [], 1);
            WarmUp();
        });
        Stems.Changed += () => Dispatcher.UIThread.Post(() => { if (!_closing.IsCancellationRequested && !_settle.IsEnabled) _settle.Start(); });
    }

    /// <summary>Takes a mix that nobody sees through what adding a tune does.</summary>
    private static void WarmUp()
    {
        var clip = new Clip
        {
            Length = 60, Out = 60, Bpm = 125, Key = "Am", Speed = 1.01, Tracks = [.. Enumerable.Range(0, Clip.TracksPerChip).Select(_ => new Track())],
            Loop = new TuneLoop(10, 20, 2), Tempo = new Curve { Points = [new CurvePoint(0, 1), new CurvePoint(60, 1.1)] }
        };
        Mix mix = Mix.FromJson(new Mix { Clips = [clip, clip.Copy()] }.ToJson());
        MixPlan.Create(mix, _ => new ClipSound(null, false, false, 0, null));
        StemService.WarmUp(clip);
        _ = Beats.Lines(clip, 0, 60).Count() + Arrangement.Of(clip, null).Length + (PositionIn(clip, 5) ?? 0) + PlaceOf(clip, 5);
        _ = Beats.Align(mix.Clips[0], 0, mix.Clips[1]) + (Blend.Previous(mix, clip)?.Start ?? 0);
        _ = MusicKey.OfClip(clip);
    }

    public static C64Roms FindRoms() => C64Roms.FromFolder(AppFolders.Roms, Path.Combine(AppContext.BaseDirectory, "roms"));

    public Mix Mix { get; private set; } = new();
    public StemService Stems { get; }

    /// <summary>Tempo and key of the tunes in the browser.</summary>
    public TuneFacts Facts { get; }
    public Player Player { get; } = new();
    private Player? _headphones;
    internal Player Monitor => _headphones ?? Player;
    internal void ConfigureMonitor()
    {
        if (_settings.HeadphoneDevice.Length == 0)
        {
            _headphones?.Dispose();
            _headphones = null;
            Stems.Budget.Follow(Player, null);
            return;
        }
        if (_headphones is null)
        {
            if (Player.IsAuditioning) Player.Stop();
            _headphones = Player.CreateMonitor();
            Stems.Budget.Follow(Player, _headphones);
            _headphones.Stopped += error => Dispatcher.UIThread.Post(() =>
            {
                if (_closing.IsCancellationRequested) return;
                if (!Monitor.IsAuditioning) Stems.Audition(null);
                if (error is not null) Failed?.Invoke(error);
            });
        }
        _headphones.MonitorGain = _settings.HeadphoneVolume / 100f;
        _headphones.ConfigureOutput(_settings.HeadphoneDevice, _settings.BufferMilliseconds,
            _settings.AutoHeadphoneBuffer ? _settings.HeadphoneBuffers : null);
    }
    public string? FilePath { get; private set; }
    public string? SelectedId { get; private set; }
    public Clip? Selected => Mix.Clips.FirstOrDefault(c => c.Id == SelectedId);
    public bool IsModified => IsEditing || (_localDirty ?? Snapshot != _saved);
    public long Revision => _revision;
    public bool IsEditing => _before is not null;
    public bool PendingRender => _settle.IsEnabled;
    public string? UnsavedSnapshot => !IsEditing && IsModified ? Snapshot : null;
    public bool CanUndo => History.Past > 0;
    public bool CanRedo => History.Future > 0;

    /// <summary>Anything that is shown may have changed.</summary>
    public event Action? Changed;
    public event Action<string>? Failed;
    public event Action? ProjectReplacedOrSaved;

    public void Select(Clip? clip)
    {
        _selection.Clear();
        if (clip is not null) _selection.Add(clip.Id);
        _selectionAnchor = SelectedId = clip?.Id;
        Changed?.Invoke();
    }

    // ---- editing -------------------------------------------------------------

    /// <summary>Starts a change that comes in many steps, such as dragging; it is undone as one.</summary>
    public void Begin([CallerMemberName] string action = "")
    {
        if (_before is not null) return;
        _action = action switch
        {
            "Put" => "Add to timeline", "AddFiles" => "Add to setlist",
            "SetOptions" => "Mix options", "ChangeSong" => "Choose subtune",
            "Duplicate" => "Duplicate tune", "Remove" => "Remove tune", "SetSound" => "Chip settings",
            "MoveInSetlist" => "Reorder setlist", "RemoveFromSetlist" => "Remove from setlist",
            "ResetTempo" => "Reset tempo", "SetGrid" => "Beat grid", "Nudge" => "Nudge tune",
            "Split" => "Split tune", "ToggleCue" => "Cue point", "BlendAll" => "Blend all",
            "EditMarkers" => "Markers and range", "EditListed" => "Setlist settings",
            "OnPointerPressed" or "OnPointerMoved" or "OnPointerReleased" => "Timeline edit",
            "Apply" => "Edit transition", "WireSlider" => "Adjust mix",
            "ShowSetlistMenu" => "Pin position", "ActionOf" => "Timeline controls",
            "" => "Edit",
            _ when action.Contains(' ') => action,
            _ => System.Text.RegularExpressions.Regex.Replace(action, "(?<=[a-z])([A-Z])", " $1")
        };
        _before = Snapshot;
        _sourcesBefore = [.. Mix.Tunes.Select(c => (c, AnalysisKey(c)))];
    }

    private (Clip Clip, Source Key)[] _sourcesBefore = [];

    /// <summary>To be called after each step.</summary>
    public void Touch()
    {
        if (_local != null) { _snapshot = null; ViewVersion++; }
        else { Mix.FollowMarkers(); InvalidateState(); }
        RefreshPlan(_local);
    }

    private void RefreshPlan(ControlEdit? edit = null)
    {
        if (_before is null) PruneSelection();
        Player.Plan = edit == null ? MixPlan.Create(Mix, Stems, preview: true)
            : Player.Plan.AdjustControl(Mix, Stems, edit.Id);
        _settle.Stop();
        _settle.Start();
        Changed?.Invoke();
    }

    public void End()
    {
        if (_before is null)
            return;
        if (_local != null) { FinishControl(_local, false); return; }
        Mix.FollowMarkers();
        InvalidateState();
        _snapshot = Mix.ToJson();
        if (_before != _snapshot)
        {
            _revision++;
            History.Record(_before, _action);
        }
        _before = null;
        // A length, song or chip change invalidates both a completed measurement
        // and any analysis still running for the old source. Queue the new key
        // once per edit, after the last drag event, and only for surviving clips.
        HashSet<Clip>? live = null;
        foreach (var (clip, key) in _sourcesBefore)
            if (AnalysisKey(clip) != key && (live ??= Mix.Tunes.ToHashSet()).Contains(clip))
            {
                clip.Analysis = null;
                _ = Analyse(clip, newSong: clip.Song != key.Song);
            }
        _sourcesBefore = [];
        RefreshPlan();
    }

    public void Edit(Action change, [CallerMemberName] string action = "")
    {
        Begin(action);
        change();
        End();
    }

    /// <summary>Takes back what was done since <see cref="Begin"/>.</summary>
    public void Cancel()
    {
        if (_before is null)
            return;
        if (_local != null) { FinishControl(_local, true); return; }
        Mix = Mix.FromJson(_before);
        _before = null;
        _sourcesBefore = [];
        RestoreAnalysis(undo: true);
        Touch();
    }

    public void Undo() => JumpHistory(-1);
    public void Redo() => JumpHistory(1);

    public void JumpHistory(int offset)
    {
        if (offset == 0 || offset < -History.Past || offset > History.Future || _before is not null)
            return;
        Travel(offset);
    }

    // ---- tunes ---------------------------------------------------------------

    public static double SongLength(Settings settings, byte[] sid, int song)
    {
        string? database = settings.HvscFolder is { } root ? Path.Combine(root, "DOCUMENTS", "Songlengths.md5") : null;
        try { return Math.Clamp(SongLengths.Lookup(database, sid, song) ?? DefaultSeconds, 1, 3600); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DefaultSeconds; }
    }

    internal Clip NewClip(string file, int song = 0)
    {
        byte[] data = StemService.ReadSid(file);
        SidFile info = SidFile.Parse(data);
        song = song >= 1 && song <= info.Songs ? song : info.StartSong;
        double length = SongLength(_settings, data, song);
        string hash = MixFile.Md5Of(data);
        var clip = new Clip
        {
            File = file, Md5 = hash, Song = song, SourceDefault = info.StartSong, Length = length, Out = length, Author = info.Author,
            HotCues = _settings.HotCues.GetValueOrDefault(SavedGrid.Key(hash, song)),
            Title = info.Title.Length > 0 ? info.Title : Path.GetFileNameWithoutExtension(file),
            Sound = _settings.NewTunes, Tracks = [.. Enumerable.Range(0, info.Chips * Clip.TracksPerChip).Select(_ => new Track())]
        };
        clip.RoleMap = _settings.RememberedRoles(clip);
        return clip;
    }

    /// <summary>Adds a tune to the mix. Without a place it goes to the end, overlapping a little.</summary>
    public bool Add(string file, double? start = null, int? lane = null, int song = 0) => Try(() => Put(NewClip(file, song), start, lane));

    private void Put(Clip clip, double? start, int? lane)
    {
        Edit(() => Place(clip, start, lane), "Add to timeline");
        _settings.Used(clip);
        Select(clip);
        if (clip.Bpm is null && clip.Key is null)
            _ = Analyse(clip, newSong: true);
    }

    private void Place(Clip clip, double? start, int? lane)
    {
        Clip? last = Mix.Clips.MaxBy(MixPlan.EndOf);
        double overlap = last is null ? 0 : Math.Min(10, (last.Out - last.In) / 4);
        clip.Start = Math.Max(0, start ?? (last is null ? 0 : MixPlan.EndOf(last) - overlap));
        clip.Lane = lane ?? (last is null ? 0 : last.Lane == 0 ? 1 : 0);
        clip.Colour = Colours.Next(Mix);
        if (clip.SourceId is { } source && !Mix.Clips.Any(c => c.SourceId == source) &&
            Mix.Setlist.Find(c => c.Id == source) is { } entry)
        {
            Mix.AppliedSetlist ??= new(Mix.Options, []);
            Mix.AppliedSetlist.Choices[source] = SetlistChoice.Of(entry);
        }
        Mix.Clips.Add(clip);
    }

    // ---- the setlist -----------------------------------------------------------

    /// <summary>Adds a tune to the setlist, at the end or before a place.</summary>
    public Clip? AddToSetlist(string file, int? index = null, int song = 0)
    {
        var (added, errors) = AddFiles([file], index, song);
        if (errors.Count > 0) Failed?.Invoke(errors[0]);
        return added.FirstOrDefault();
    }

    /// <summary>A group of dropped or picked files is one edit, even if some files cannot be read.</summary>
    public (List<Clip> Added, List<string> Errors) AddFiles(IEnumerable<string> files, int? index = null, int song = 0)
    {
        List<Clip> added = [];
        List<string> errors = [];
        foreach (string file in files)
        {
            try { added.Add(NewClip(file, song)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add($"{Path.GetFileName(file)}: {e.Message}");
            }
        }
        AddPrepared(added, index);
        return (added, errors);
    }

    internal void AddPrepared(List<Clip> added, int? index = null, bool timeline = false, double? start = null, int? lane = null)
    {
        if (added.Count == 0) return;
        Begin(timeline ? "Add to timeline" : "Add to setlist");
        if (timeline)
            foreach (var clip in added)
            {
                Place(clip, start, lane);
                if (start.HasValue) start = MixPlan.EndOf(clip);
            }
        else Mix.Setlist.InsertRange(Math.Clamp(index ?? int.MaxValue, 0, Mix.Setlist.Count), added);
        foreach (Clip clip in added) _settings.Used(clip);
        foreach (Clip clip in added) _ = Analyse(clip, newSong: true);
        End();
        if (timeline) Select(added[0]);
    }

    public AutoMixOptions Options => Mix.Options ?? _settings.Defaults;

    public void SetOptions(AutoMixOptions choice)
    {
        if (Options == choice) return;
        _settings.Defaults = choice;
        if (Mix.Tunes.Any() || CanUndo || CanRedo)
            Edit(() => Mix.Options = choice);
        else
        {
            bool clean = !IsModified;
            Mix.Options = choice;
            InvalidateState();
            if (clean) Saved(Snapshot);
            Changed?.Invoke();
        }
    }

    public void MoveInSetlist(string id, int index)
    {
        int now = Mix.Setlist.FindIndex(c => c.Id == id);
        if (now < 0) return;
        index = Math.Clamp(index, 0, Mix.Setlist.Count - 1);
        if (now == index)
            return;
        Edit(() =>
        {
            Clip clip = Mix.Setlist[now];
            Mix.Setlist.RemoveAt(now);
            Mix.Setlist.Insert(index, clip);
        });
    }

    public void RemoveFromSetlist(string id) => Edit(() => Mix.Setlist.RemoveAll(c => c.Id == id));

    /// <summary>Puts a tune of the setlist into the mix. It stays in the list.</summary>
    public void PutFromSetlist(string id, double? start = null, int? lane = null) =>
        PutBlock([id], start, lane);

    public void PutBlock(IEnumerable<string> ids, double? start = null, int? lane = null)
    {
        var selected = ids.ToHashSet();
        var copies = Mix.Setlist.Where(t => selected.Contains(t.Id)).Select(t =>
        {
            Clip clip = t.Copy();
            clip.SourceId = t.Id;
            clip.Id = Guid.NewGuid().ToString("N");
            if (clip.MaxSeconds is > 0) clip.Out = Math.Min(clip.Out, clip.In + clip.MaxSeconds.Value);
            (clip.MaxSeconds, clip.Pinned) = (null, false);
            return clip;
        }).ToArray();
        if (copies.Length == 0) return;
        Edit(() =>
        {
            foreach (Clip clip in copies)
            {
                Place(clip, start, lane);
                if (start.HasValue) start = MixPlan.EndOf(clip);
            }
        }, copies.Length > 1 ? "Add block to timeline" : "Add to timeline");
        Select(copies[0]);
        foreach (Clip clip in copies)
            if (clip.Analysis is null) _ = Analyse(clip, newSong: true);
    }

    /// <summary>Makes a finished mix of the setlist in place of the one there is. That is one step to undo.</summary>
    public async Task<string> MakeMix(Action<string, double> progress, CancellationToken cancel, bool update = false,
        Func<MixProposal, Task<bool>>? preview = null, bool sort = false, bool quick = false, bool warningsOnly = false)
    {
        long start = _revision;
        void CheckCurrent()
        {
            cancel.ThrowIfCancellationRequested();
            if (_revision != start || _before is not null)
                throw new InvalidOperationException("The project changed. Run Make the mix again to use your changes.");
        }
        CheckCurrent();
        Clip[] tunes = [.. Mix.Setlist];
        if (tunes.Length == 0) throw new InvalidOperationException("The setlist is empty.");
        if (!sort && !update && Mix.Clips.Any(c => c.Locked || c.LockTransition))
            throw new InvalidOperationException("Use Update mix or remove the timeline locks before rebuilding.");
        AutoMixOptions options = Options;
        if (quick && sort) throw new InvalidOperationException("Choose Quick Mix or Best order separately.");
        // Quick Mix takes the current estimates. The original setlist keeps
        // measuring, and only an explicit Optimize can replace the draft.
        for (int i = 0; !quick && i < tunes.Length; i++)
        {
            Clip tune = tunes[i];
            progress($"Analysing {i + 1} of {tunes.Length}  ·  {tune.Title}", (double)i / tunes.Length);
            await Analyse(tune).WaitAsync(cancel);
            CheckCurrent();
            if (tune.Analysis is null && (!options.DjMix || sort)) throw new InvalidOperationException($"Could not analyse {tune.Title}. Check the tune file and try again.");
        }
        progress(sort ? "Comparing setlist orders" : "Building transitions", 1);
        CheckCurrent();
        // The editor stays usable while the mix is built. Work only on private copies.
        var before = new Mix { Gain = Mix.Gain, Options = options,
            ReviewedTransitions = Mix.ReviewedTransitions == null ? null : new(Mix.ReviewedTransitions),
            Setlist = [.. tunes.Select(t => t.Copy())], Clips = [.. Mix.Clips.Select(c => c.Copy())] };
        // The palette owns Avalonia brushes. Initialise it on the window thread.
        int colours = Colours.Tunes.Length;
        AutoMixOptions planning = quick ? options with { TargetSeconds = 0 } : options;
        if (planning.DjMix && !sort && !quick && !warningsOnly)
        {
            progress("Preparing DJ previews", 0);
            IProgress<double> preparing = new Progress<double>(p =>
            {
                if (!cancel.IsCancellationRequested && _revision == start) progress("Preparing DJ previews", p);
            });
            var previewAudio = await DjPreview.Prepare(Stems, before.Setlist, preparing.Report, cancel);
            CheckCurrent();
            planning = planning with { Preview = previewAudio };
            progress("Comparing DJ transitions", 1);
        }
        if (planning.DjMix && !sort && !warningsOnly && _settings.UseLibrarySamples && _settings.Samples.Count > 0)
        {
            var library = await LibrarySamples(cancel);
            CheckCurrent();
            planning = planning with { LocalSamples = library };
        }
        MixProposal proposal = await Task.Run(() => warningsOnly ? MixProposal.ForSelection(before, planning) :
            MixProposal.Prepare(before, planning, colours, update, sort, cancel), cancel).WaitAsync(cancel);
        CheckCurrent();
        if (preview is not null && !await preview(proposal)) return "Preview closed. No changes applied.";
        CheckCurrent();
        if (proposal.Order is { } order)
        {
            var positions = before.Setlist.Index().ToDictionary(p => p.Item, p => p.Index);
            Edit(() => Mix.Setlist = [.. order.Select(c => tunes[positions[c]])], "Best order");
            return "Setlist sorted. The timeline is unchanged. Ctrl+Z to undo.";
        }
        if (proposal.StudioDraft?.Options is { } revised && revised.TargetSeconds != options.TargetSeconds)
            options = options with { TargetSeconds = revised.TargetSeconds };
        var clips = (proposal.StudioDraft ?? proposal.Accepted?.Draft ?? proposal.Timed ?? proposal.After).Clips;
        Player.Stop();
        Edit(() =>
        {
            var previous = Mix.Clips;
            Mix.Clips = clips;
            Mix.FollowMarkers(previous);
            if (proposal.StudioDraft != null && options.TargetSeconds != Options.TargetSeconds) Mix.Options = options;
            if (proposal.Accepted == null && !proposal.TimelineOnly)
            {
                Mix.QuickMix = quick;
                Mix.AppliedSetlist = SetlistState.Capture(Mix);
            }
        }, quick ? "Quick Mix" : update ? "Update mix" : "Build mix");
        Select(null);
        if (proposal.Accepted is { } choice)
            return $"{choice.Applied.Count} transitions updated   ·   {TimelineView.Clock(AutoMix.Duration(clips), false)}. Other setlist changes stay pending. Ctrl+Z to undo.";
        if (proposal.TimelineOnly)
            return $"Draft applied   ·   {TimelineView.Clock(AutoMix.Duration(clips), true)}. Other setlist changes stay pending. Ctrl+Z to undo.";
        if (quick)
            return "Quick Mix ready. Play or edit now. Optimize mix uses full measurements and your duration target.";
        int blended = Blend.Transitions(Mix).Count(t => t.Kind is TransitionKind.Matched or TransitionKind.Faded);
        int pairs = Mix.Decks.Count() - 1;
        string transitions = pairs > 0 ? $"  ·  {blended} of {pairs} transitions blended" : "";
        if (options.DjMix && pairs > 0)
        {
            transitions += DjSummary(clips);
            int unreadable = tunes.Count(c => c.Analysis == null);
            int fallback = clips.Count(c => c.FadeIn?.Dj?.MissingAudio == true);
            if (unreadable > 0 || fallback > 0)
                transitions += $"   ·   Check Transitions • {unreadable} unanalysed tunes • {fallback} pairs without audio";
        }
        double duration = AutoMix.Duration(clips);
        return $"Mix ready  ·  {TimelineView.Clock(duration, false)}{MainWindow.TargetDifference(duration, options)}{transitions}.{LargeChanges(clips)} Press Space to play or Ctrl+Z to undo.";
    }

    public void ChangeSong(Clip clip, int song) => Try(() =>
    {
        double length = SongLength(_settings, StemService.ReadSid(clip.File), song);
        Edit(() =>
        {
            (clip.Song, clip.Length, clip.In, clip.Out) = (song, length, 0, length);
            clip.ClearRoles();
            clip.MustPlay = null;
            clip.RoleMap = _settings.RememberedRoles(clip);
            (clip.Loop, clip.Bpm, clip.Key, clip.FirstBeat, clip.Tuning) = (null, null, null, 0, 0);
            (clip.Analysis, clip.LevelDb) = (null, 0);
            clip.GridByHand = false;
            clip.GridAnchors = null;
            clip.HotCues = clip.Md5 is string hash ? _settings.HotCues.GetValueOrDefault(SavedGrid.Key(hash, song)) : null;
            (clip.Cues, clip.FadeIn, clip.FadeOut) = ([], null, null);
            clip.PatternTakes = null;
            foreach (Curve curve in clip.Curves)
                curve.Points.Clear();
            foreach (Track track in clip.Tracks)
                (track.Loop, track.Volume) = (null, new Curve());
        });
    });

    private readonly record struct Source(string File, int Song, double Length, ChipSound? Sound, string? Md5);
    private sealed record PendingAnalysis(Task<TuneAnalysis> Estimate, Task<TuneAnalysis> Grid, Task<TuneAnalysis> Details);
    private readonly Dictionary<Source, PendingAnalysis> _analysis = [];
    // At most two full measurements and two recordings ahead of them. A large
    // drop must not keep an entire folder of unmeasured recordings alive.
    private readonly SemaphoreSlim _analysisSlots = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private static Source AnalysisKey(Clip clip) => new(clip.File, clip.Song, clip.Length, clip.Sound?.Reduced, clip.Md5);
    internal async Task RetryDj(Clip clip)
    {
        if (clip.Analysis != null) return;
        await Analyse(clip);
        if (clip.Analysis != null && clip.SourceId is { } source &&
            Mix.Setlist.Find(c => c.Id == source && AnalysisKey(c) == AnalysisKey(clip)) is { } entry)
            entry.Analysis = clip.Analysis;
    }

    public bool IsAnalysing(Clip clip) => clip.Analysis is null && _analysis.ContainsKey(AnalysisKey(clip));
    public bool HasQuickResult(Clip clip) => clip.Analysis is null &&
        _analysis.TryGetValue(AnalysisKey(clip), out var work) && work.Grid.IsCompletedSuccessfully;

    public bool IsProvisional(Clip clip) => !clip.GridByHand && clip.Analysis is null &&
        _analysis.TryGetValue(AnalysisKey(clip), out var work) && work.Estimate.IsCompletedSuccessfully &&
        !work.Grid.IsCompleted && work.Estimate.Result.Bpm == clip.Bpm;

    public Task MeasureGrid(Clip clip) => Analyse(clip);

    private void RestoreAnalysis(bool undo = false)
    {
        // Confidence and voice roles are derived data, so they are absent from
        // saved projects and undo snapshots even when the tune has a BPM.
        foreach (var list in new[] { Mix.Setlist, Mix.Clips })
        foreach (Clip clip in list)
        {
            bool factsOnly = list == Mix.Clips && (clip.Bpm is not null || clip.Key is not null);
            if (undo && Facts.Peek(clip) is { } known)
            {
                clip.Analysis = known;
                if (factsOnly) continue;
                if (clip.Bpm is null) (clip.Bpm, clip.FirstBeat) = (known.Bpm, known.FirstBeat);
                if (clip.Key is null) (clip.Key, clip.Tuning) = (known.Key, known.Tuning);
            }
            else if (File.Exists(clip.File))
                _ = Analyse(clip, factsOnly: factsOnly);
        }
    }

    private async Task<TuneAnalysis> FindTempo(Source key, TaskCompletionSource<TuneAnalysis> estimate,
        TaskCompletionSource<TuneAnalysis> grid)
    {
        await _analysisSlots.WaitAsync(_closing.Token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Facts.Analyse(key.File, key.Song, key.Length, key.Sound,
                result => grid.TrySetResult(result), result => estimate.TrySetResult(result)), _closing.Token).ConfigureAwait(false);
        }
        finally { _analysisSlots.Release(); }
    }

    /// <summary>Share pending work between duplicate tunes, undo and Make the mix.</summary>
    private async Task Analyse(Clip clip, bool newSong = false, bool factsOnly = false)
    {
        var key = AnalysisKey(clip);
        bool notify = false;
        if (!_analysis.TryGetValue(key, out var work))
        {
            var estimate = new TaskCompletionSource<TuneAnalysis>(TaskCreationOptions.RunContinuationsAsynchronously);
            var grid = new TaskCompletionSource<TuneAnalysis>(TaskCreationOptions.RunContinuationsAsynchronously);
            _analysis[key] = work = new(estimate.Task, grid.Task, FindTempo(key, estimate, grid));
        }

        void Accept(TuneAnalysis found, bool final, TuneAnalysis? early = null)
        {
            if (_closing.IsCancellationRequested) return;
            // Undo may replace the object. A new song or a beat tapped in the meantime takes precedence.
            if (Mix.Tunes.FirstOrDefault(c => c.Id == clip.Id && AnalysisKey(c) == key) is not { } current)
                return;
            if (!final && (factsOnly || current.Analysis is not null)) return;
            if (current.Analysis == found) return;
            TuneAnalysis? old = current.Analysis ?? early;
            notify = true;
            bool clean = !IsModified;
            var before = (current.Bpm, current.FirstBeat, current.Key, current.Tuning);
            // Only a complete measurement may be used for levelling and smart transitions.
            if (final) current.Analysis = found;
            if (factsOnly) return;
            if (newSong && !current.GridByHand && current.Bpm is null && found.ContentId is { } hash
                && _settings.Grids.TryGetValue(SavedGrid.Key(hash, current.Song), out var saved))
                (current.Bpm, current.FirstBeat, current.GridByHand, current.GridAnchors) = (saved.Bpm, saved.FirstBeat, true, saved.Anchors);
            else if (!current.GridByHand && (current.Bpm is null || (old is not null && current.Bpm == old.Bpm && current.FirstBeat == old.FirstBeat)))
                (current.Bpm, current.FirstBeat) = (found.Bpm, found.FirstBeat);
            if (current.Key is null || (old is not null && current.Key == old.Key && current.Tuning == old.Tuning))
                (current.Key, current.Tuning) = (found.Key, found.Tuning);
            if (before == (current.Bpm, current.FirstBeat, current.Key, current.Tuning)) return;
            InvalidateState();
            if (clean) Saved(Snapshot);
            else _saveNumber++; // An old control inverse cannot undo a new grid or key.
            if (Mix.Clips.Contains(current) && !_settle.IsEnabled) _settle.Start();
        }
        try
        {
            TuneAnalysis? early = null;
            if (!work.Grid.IsCompleted && !work.Details.IsCompleted &&
                await Task.WhenAny(work.Estimate, work.Grid, work.Details) == work.Estimate)
            {
                early = await work.Estimate;
                Accept(early, false);
                if (notify) Changed?.Invoke();
            }
            // A warm full cache needs no intermediate notification.
            if (!work.Details.IsCompleted && await Task.WhenAny(work.Grid, work.Details) == work.Grid)
            {
                var previous = early ?? (work.Estimate.IsCompletedSuccessfully ? work.Estimate.Result : null);
                early = await work.Grid;
                Accept(early, false, previous);
                if (notify) Changed?.Invoke();
            }
            Accept(await work.Details, true, early);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            if (!_closing.IsCancellationRequested && Mix.Tunes.FirstOrDefault(c => c.Id == clip.Id && AnalysisKey(c) == key) is { } current)
            {
                current.Analysis = null;
                notify = true;
                Failed?.Invoke($"{clip.Title}: {e.Message}");
            }
        }
        finally
        {
            if (_analysis.GetValueOrDefault(key) == work) _analysis.Remove(key);
            if (notify && !_closing.IsCancellationRequested) Changed?.Invoke();
        }
    }

    /// <summary>Gives tunes the sound of other chips. They are rendered anew for it.</summary>
    public void SetSound(IEnumerable<Clip> clips, ChipSound sound) => Edit(() =>
    {
        // The window with the settings may have been open while an undo replaced the objects.
        HashSet<string> wanted = [.. clips.Select(c => c.Id)];
        foreach (Clip clip in Mix.Clips.Where(c => wanted.Contains(c.Id)))
            clip.Sound = sound.Reduced;
    });

    public void Remove(Clip clip) => RemoveSelection(clip, false);

    public void Duplicate(Clip clip)
    {
        if (SelectedBlock(clip) is { } block)
        {
            Clip[] copies = [];
            Edit(() => copies = block.Duplicate(Mix), "Duplicate selection");
            SelectMany(copies);
            foreach (var clone in copies)
                if (clone.Analysis is null && File.Exists(clone.File)) _ = Analyse(clone);
            return;
        }
        Clip copy = clip.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Start = MixPlan.EndOf(clip);
        Edit(() => Mix.Clips.Add(copy));
        Select(copy);
    }

    /// <summary>The clip whose beat this one should follow: the latest that starts before it.</summary>
    public Clip? Leader(Clip clip) => Mix.Clips.Where(c => c != clip && c.Bpm is not null && c.Start <= clip.Start).MaxBy(c => c.Start);

    /// <summary>Gives a clip the tempo its leader has where this one starts, and puts beat on beat.</summary>
    public void MatchLeader(Clip clip)
    {
        if (clip.ProtectTempo || Blend.Protected(Mix).Contains(clip))
        {
            Failed?.Invoke("Tempo is protected. Open Tempo assistant or unlock the tune first.");
            return;
        }
        if (clip.Bpm is not double own || Leader(clip) is not { Bpm: double bpm } leader)
            return;
        var time = new TimeMap(leader.Speed, leader.Tempo);
        double heard = time.ToHeard(leader.In) + clip.Start - leader.Start;
        double speed = Beats.Fold(bpm * time.TempoAt(Math.Clamp(time.ToArranged(heard), leader.In, leader.Out)) / own);
        speed = Blend.LimitedSpeed(clip, speed, Options.Blend);
        Edit(() =>
        {
            (clip.Speed, clip.SpeedByHand) = (speed, false);
            clip.SpeedFromLeader = speed != 1;
            if (clip.FadeIn is null)
                clip.Start = Math.Max(0, Beats.Align(clip, clip.Start, leader) ?? clip.Start);
            Blend.Again(Mix, clip, Options.Blend);
        });
        Failed?.Invoke($"{clip.Title} runs at {own * speed:F1} BPM now. R gives it its original {own:F1} back.");
    }

    /// <summary>Gives a tune its original tempo back, or all of them. Blends are drawn anew for it.</summary>
    public void ResetTempo(Clip? clip) => ResetTempo(clip, false);

    internal static bool HasTempoChanges(Clip clip) => clip.Speed != 1 || clip.Tempo.Points.Any(p => p.Value != 1);

    internal void ResetTempo(Clip? clip, bool clearCurves)
    {
        if (clip?.Sample != null) { Failed?.Invoke("Select the host tune to edit its tempo."); return; }
        var anchors = Blend.Protected(Mix);
        if (clip != null && anchors.Contains(clip))
        {
            Failed?.Invoke("Skipped a locked tune. Unlock the tune or transition first.");
            return;
        }
        Edit(() =>
        {
            if (clip == null) ReturnToGlide();
            Blend.ResetTempo(Mix, clip == null ? Mix.Clips : [clip], Options.Blend with { KeepCurves = clearCurves });
        }, clearCurves ? "Clear tempo curves" : "Reset tempo");
        Failed?.Invoke(TempoStatus(clip, clearCurves, clip == null ? anchors.Count : 0));
    }

    private void ReturnToGlide()
    {
        Mix.Options = Options with { MedianTempo = false, DjMix = false };
        if (Mix.AppliedSetlist is { Options: { } used } state)
            Mix.AppliedSetlist = state with { Options = used with { MedianTempo = false, DjMix = false } };
    }

    private string TempoStatus(Clip? clip, bool clear, int skipped)
    {
        string summary = clear ? "Original tempo, including transitions." : "Base tempo restored. Transitions can still glide.";
        return (clip == null ? summary : $"{clip.Title} · {summary}") + (skipped == 0 ? "" : $"  Skipped {skipped} locked.");
    }

    internal async Task ResetLargeMix(bool clear, Action<double> progress, CancellationToken token)
    {
        if (IsEditing) throw new InvalidOperationException("Finish editing first.");
        var revision = Revision;
        var source = Mix;
        var draft = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain };
        var options = Options with { MedianTempo = false, DjMix = false };
        var skipped = Blend.Protected(draft).Count;
        await Task.Run(() => Blend.ResetGroup(draft, draft.Clips, options.Blend with { KeepCurves = clear },
            token, progress), token);
        token.ThrowIfCancellationRequested();
        if (source != Mix || revision != Revision || IsEditing)
            throw new InvalidOperationException("Project changed. Tempo reset discarded.");
        Edit(() =>
        {
            ReturnToGlide();
            var previous = Mix.Clips;
            Mix.Clips = draft.Clips;
            Mix.FollowMarkers(previous);
        }, clear ? "Clear tempo curves" : "Reset tempo");
        Failed?.Invoke(TempoStatus(null, clear, skipped));
    }

    public static bool HasOwnTempo(Clip clip) => clip.Speed == 1 && (clip.Tempo.IsEmpty || Blend.OwnTempo(clip).Points.All(p => p.Value == 1));

    /// <summary>To be called when the speed or drift of a tune was changed by hand, before <see cref="End"/>.</summary>
    public void KeepInStep(Clip clip) => Blend.Again(Mix, clip, Options.Blend);

    // ---- passing from tune to tune -----------------------------------------------

    public Clip? Previous(Clip clip) => Blend.Previous(Mix, clip);

    public void BlendIn(Clip clip)
    {
        if (Previous(clip) is not { } old)
        {
            Failed?.Invoke("There is no tune before this one to blend from.");
            return;
        }
        string? done = null;
        Edit(() => done = Blend.Between(Mix, old, clip, Options.Blend));
        Failed?.Invoke(done is null ? $"\"{old.Title}\" and \"{clip.Title}\" are too short to blend." : $"{old.Title} to {clip.Title}: {done}.{LargeChanges([clip])}");
    }

    private const double LargeChange = 0.12;

    /// <summary>What the ear notices: tunes that now run much faster or slower than they were written.</summary>
    private static string LargeChanges(IEnumerable<Clip> clips)
    {
        string[] large = [.. clips.Select(c => (c.Title, Change: c.Speed - 1)).Where(c => Math.Abs(c.Change) > LargeChange)
            .Select(c => $"{c.Title} {Math.Abs(c.Change):P0} {(c.Change > 0 ? "faster" : "slower")}")];
        return large.Length == 0 ? "" : $" Mind the tempo: {string.Join(", ", large)}.";
    }

    private static string DjSummary(List<Clip> clips)
    {
        int samples = clips.Count(c => c.Sample is not null);
        int loops = clips.Count(c => c.Sample is null && DjMix.LoopVoice(c) > 0);
        return $"  ·  DJ Mix loops on {loops} of {clips.Count - samples - 1} transitions  ·  {samples} samples";
    }

    private Task<LibrarySample[]> LibrarySamples(CancellationToken cancel)
    {
        var entries = _settings.Samples.ToArray();
        return Task.Run(() => LibrarySample.Available(entries, cancel), cancel);
    }

    public async void BlendAll()
    {
        var blend = Options.Blend;
        if (blend.DjMix && _settings.UseLibrarySamples && _settings.Samples.Count > 0)
        {
            long revision = _revision;
            try { blend = blend with { LocalSamples = await LibrarySamples(_closing.Token) }; }
            catch (OperationCanceledException) { return; }
            if (_closing.IsCancellationRequested || revision != _revision || _before != null) return;
        }
        int done = 0, all = Math.Max(0, Mix.Decks.Count() - 1);
        if (all > 0)
            Edit(() =>
            {
                done = Blend.All(Mix, blend);
                // This applies the blending options, but it does not redo trims or levelling.
                if (Mix.AppliedSetlist is { Options: { } used } state)
                    Mix.AppliedSetlist = state with { Options = Options with
                    {
                        MostSeconds = used.MostSeconds, TargetSeconds = used.TargetSeconds, LevelVolumes = used.LevelVolumes
                    } };
            });
        Failed?.Invoke(all == 0 ? "Blending takes two tunes or more." : $"{done} of {all} transitions blended{(Options.DjMix ? DjSummary(Mix.Clips) : "")}.{LargeChanges(Mix.Clips)}");
    }

    /// <summary>Changes the pitch as little as possible so that the key fits the tune before.</summary>
    public void MatchKey(Clip clip)
    {
        if (Previous(clip) is not { } old || MusicKey.PitchToFit(clip, old) is not double pitch)
            return;
        Edit(() => clip.Semitones = Math.Abs(pitch) < 0.03 ? 0 : pitch);
        Failed?.Invoke($"{MusicKey.OfClip(clip)} fits {MusicKey.OfClip(old)} of \"{old.Title}\", pitch {(clip.Semitones == 0 ? "unchanged" : $"{clip.Semitones:+0.##;-0.##} semitones")}.");
    }

    /// <summary>The arranged position of a clip that is heard at a place of the timeline, if it is.</summary>
    public static double? PositionIn(Clip clip, double seconds)
    {
        var time = new TimeMap(clip.Speed, clip.Tempo);
        double at = time.ToArranged(seconds - clip.Start + time.ToHeard(clip.In));
        return at >= clip.In && at <= clip.Out ? at : null;
    }

    public static double PlaceOf(Clip clip, double arranged)
    {
        var time = new TimeMap(clip.Speed, clip.Tempo);
        return clip.Start + time.ToHeard(arranged) - time.ToHeard(clip.In);
    }

    /// <summary>An arranged position for a cut, on the beat if wanted, and only well inside the clip.</summary>
    private static double? CutIn(Clip clip, double seconds, bool snap)
    {
        if (PositionIn(clip, seconds) is not double at)
            return null;
        if (snap)
            at = Beats.Snap(clip, at);
        return at > clip.In + 0.1 && at < clip.Out - 0.1 ? at : null;
    }

    /// <summary>Takes off what lies before a place, or behind it. What stays keeps its place in the mix.</summary>
    public void Trim(Clip clip, double seconds, bool start, bool snap)
    {
        if (CutIn(clip, seconds, snap) is not double at)
            Failed?.Invoke("The playhead is not inside the chosen tune.");
        else if (start)
            Edit(() => (clip.Start, clip.In) = (PlaceOf(clip, at), at));
        else
            Edit(() => clip.Out = at);
    }

    /// <summary>Makes two clips of one, which together sound as before.</summary>
    public void Split(Clip clip, double seconds, bool snap)
    {
        if (CutIn(clip, seconds, snap) is not double at)
        {
            Failed?.Invoke("The playhead is not inside the chosen tune.");
            return;
        }
        Clip rest = clip.Copy();
        rest.Id = Guid.NewGuid().ToString("N");
        Edit(() =>
        {
            clip.Colour = rest.Colour = Array.IndexOf(Colours.Tunes, Colours.OfClip(Mix, clip));
            (rest.Start, rest.In, rest.FadeIn) = (PlaceOf(clip, at), at, null);
            (clip.Out, clip.FadeOut) = (at, null);
            Mix.Clips.Insert(Mix.Clips.IndexOf(clip) + 1, rest);
            for (int i = 0; i < Mix.Markers.Count; i++)
                if (Mix.Markers[i].Anchor is { } link && link.ClipId == clip.Id && link.Position(clip) >= at)
                    Mix.Markers[i] = Mix.Markers[i] with { Anchor = link with { ClipId = rest.Id } };
        });
        Select(rest);
    }

    /// <summary>Plays four bars from a place twice, or takes the tune's loop away.</summary>
    public void ToggleLoop(Clip clip, double seconds, bool snap, int voice = -1)
    {
        if (voice >= 0)
        {
            Track track = clip.Tracks[voice];
            if (track.Loop is not null)
                Edit(() => track.Loop = null);
            else if (CutIn(clip, seconds, snap) is not double from)
                Failed?.Invoke("The playhead is not inside the chosen tune.");
            else
            {
                // As one drawn with the mouse it goes on to the end of the tune.
                double bars = Math.Min(clip.Bpm is double tempo ? 16 * 60 / tempo : 8, clip.ArrangedLength - from);
                if (bars < 0.1)
                    Failed?.Invoke("There is nothing left to loop from here.");
                else
                    Edit(() => track.Loop = new VoiceLoop(from, from + bars, Math.Max(from + bars, clip.Out)));
            }
            return;
        }
        if (clip.Loop is not null)
        {
            Edit(() => clip.SetLoop(null));
            return;
        }
        if (CutIn(clip, seconds, snap) is not double at)
        {
            Failed?.Invoke("The playhead is not inside the chosen tune.");
            return;
        }
        double length = clip.Bpm is double bpm ? 16 * 60 / bpm : 8;
        if (at + length > clip.Length)
            Failed?.Invoke("There are no four bars left from here.");
        else
            Edit(() => clip.SetLoop(new TuneLoop(at, at + length, 2)));
    }

    /// <summary>Counts the bars from here on; with snapping from the nearest beat.</summary>
    public void SetBar(Clip clip, double seconds, bool snap)
    {
        if (clip.Bpm is null || PositionIn(clip, seconds) is not double at)
            return;
        SetGrid(clip, clip.Bpm.Value, clip.ToTune(snap ? Beats.Snap(clip, at) : at));
    }

    public void SetGrid(Clip clip, double bpm, double first, bool byHand = true)
    {
        if (!new SavedGrid(bpm, first).IsValid) return;
        SetGuides(clip, bpm, first, byHand, clip.GridAnchors, clip.HotCues);
    }

    internal void SetGuides(Clip clip, double? bpm, double first, bool byHand, BeatAnchor[]? anchors, HotCue[]? hotCues)
    {
        if (bpm is not null && !new SavedGrid(bpm.Value, first, anchors).IsValid || !BeatAnchor.Valid(anchors) || !HotCue.Valid(hotCues)) return;
        void Set(Clip target)
        {
            (target.Bpm, target.FirstBeat, target.GridByHand) = (bpm, first, byHand);
            (target.GridAnchors, target.HotCues) = (anchors, hotCues);
        }
        Edit(() =>
        {
            Set(clip);
            if (clip.SourceId is { } source && Mix.Setlist.Find(c => c.Id == source && c.Song == clip.Song && c.File == clip.File) is { } entry)
            {
                Set(entry);
                if (Mix.AppliedSetlist is { } state && state.Choices.GetValueOrDefault(source) is { } used)
                    state.Choices[source] = used with { ManualTempo = byHand ? bpm : null, Origin = byHand ? first : 0, Guides = SetlistChoice.GuideStamp(entry) };
            }
        });
    }

    /// <summary>Moves a clip by a beat, or finely by 5 ms, for beats that lie a little apart.</summary>
    public void Nudge(Clip clip, int direction, bool fine)
    {
        double step = fine || clip.Bpm is not double bpm ? 0.005 : 60 / bpm / new TimeMap(clip.Speed, clip.Tempo).TempoAt(clip.In);
        Translate(clip, direction * step, 0);
    }

    /// <summary>Sets a cue, or takes away the one that is there.</summary>
    public void ToggleCue(Clip clip, double seconds, bool snap)
    {
        if (PositionIn(clip, seconds) is not double at)
            return;
        if (snap)
            at = Beats.Snap(clip, at);
        int there = clip.Cues.FindIndex(c => Math.Abs(c - at) < 0.05);
        Edit(() =>
        {
            if (there >= 0) clip.Cues.RemoveAt(there);
            else clip.Cues = [.. clip.Cues.Append(at).Order()];
        });
    }

    /// <summary>
    /// Tempo from taps, given as positions in the tune. The taps are a line through the
    /// numbers of the beats; the last bar of it says where the beats lie.
    /// </summary>
    public static (double Bpm, double FirstBeat)? FromTaps(IReadOnlyList<double> taps)
    {
        if (taps.Count < 4)
            return null;
        double[] gaps = [.. taps.Zip(taps.Skip(1), (a, b) => b - a).Order()];
        double gap = gaps[gaps.Length / 2];
        if (gaps[0] <= 0.1 || gap > 2)
            return null;
        double[] numbers = new double[taps.Count];
        for (int i = 1; i < numbers.Length; i++)
            numbers[i] = numbers[i - 1] + Math.Max(1, Math.Round((taps[i] - taps[i - 1]) / gap));
        double meanN = numbers.Average(), meanT = taps.Average();
        double slope = numbers.Zip(taps, (n, t) => (n - meanN) * (t - meanT)).Sum() / numbers.Sum(n => (n - meanN) * (n - meanN));
        double bpm = 60 / slope;
        return bpm is >= Beats.MinBpm and <= Beats.MaxBpm ? (bpm, meanT - meanN * slope) : null;
    }

    // ---- playing ---------------------------------------------------------------

    public void Audition(string file, int song = 0, ChipSound? sound = null) => Try(() =>
    {
        byte[] data = StemService.ReadSid(file);
        _ = SidFile.Parse(data);
        Stems.Audition(file, song);
        Monitor.Audition(data, song, _roms, sound ?? _settings.NewTunes);
        _settings.Heard(file);
    });

    // ---- files -----------------------------------------------------------------

    public void New()
    {
        Player.Stop();
        Reset(new Mix(), null);
    }

    public bool Open(string path) => Try(() =>
    {
        bool package = ProjectPackage.IsPackage(path);
        if (package)
            path = ProjectPackage.Import(path);
        Mix mix = MixFile.Load(path, _settings.HvscFolder);
        OpenLoaded(mix, path, package);
    });

    public void OpenLoaded(Mix mix, string path, bool package = false, bool recovered = false)
    {
        Player.Stop();
        Reset(mix, recovered || IsExample(path) ? null : path, recovered);
        if (FilePath is not null) _settings.Remember(FilePath);
        if (package) Failed?.Invoke($"Unpacked to {Path.GetDirectoryName(path)}");
        ReportMissing();
    }

    /// <summary>Writes the mix and its tunes into one 7z file.</summary>
    public bool Pack(string path) => Try(() => ProjectPackage.Export(path, Mix, _settings.HvscFolder));

    private static string? _examples;

    /// <summary>The mixes that come with the program.</summary>
    public static string[] Examples
    {
        get
        {
            _examples ??= new[] { Path.Combine(AppContext.BaseDirectory, "examples"), Path.Combine(AppContext.BaseDirectory, "..", "Resources", "examples") }.FirstOrDefault(Directory.Exists) ?? "";
            return _examples.Length == 0 ? [] : [.. Directory.GetFiles(_examples, "*.sidmix").Order(StringComparer.Ordinal)];
        }
    }

    private static bool IsExample(string path) => Examples.Any(e => Path.GetFullPath(e) == Path.GetFullPath(path));

    private void ReportMissing()
    {
        string[] missing = [.. Mix.ProjectTunes.Where(c => !File.Exists(c.File)).Select(c => c.Title).Distinct()];
        if (missing.Length > 0)
            Failed?.Invoke($"Not found: {string.Join(", ", missing)}. Choose Recent → Repair project… to find them.");
    }

    /// <summary>Looks again for tunes that were missing, after another folder was chosen for the collection.</summary>
    public void Relocate()
    {
        bool saved = !IsModified, found = false;
        foreach (Clip clip in Mix.ProjectTunes)
            found |= MixFile.Locate(clip, _settings.HvscFolder);
        if (!found)
            return;
        _revision++;
        if (saved)
            Saved(Mix.ToJson());
        else _saveNumber++;
        RestoreAnalysis();
        Touch();
        ReportMissing();
    }

    public bool Save(string path) => Try(() =>
    {
        MixFile.Save(path, Mix, _settings.HvscFolder);
        FilePath = path;
        Saved(Snapshot);
        _settings.Remember(path);
        ProjectReplacedOrSaved?.Invoke();
        Changed?.Invoke();
    });

    private void Reset(Mix mix, string? path, bool recovered = false)
    {
        _headphones?.Stop();
        ProjectReplacedOrSaved?.Invoke();
        _revision++;
        mix.Options ??= _settings.Defaults;
        _local = null;
        _before = null;
        History.Clear();
        (Mix, FilePath, SelectedId) = (mix, path, null);
        _selection.Clear();
        _selectionAnchor = null;
        InvalidateState();
        // A recovered mix always needs Save As, even if the damaged original still exists.
        Saved(recovered ? "" : Snapshot);
        RestoreAnalysis();
        Stems.Prioritize(0, 0, 0);
        RefreshPlan();
    }

    private bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Failed?.Invoke(e.Message);
            return false;
        }
    }

    public void Dispose()
    {
        _settle.Stop();
        _closing.Cancel();
        Facts.Dispose();
        _headphones?.Dispose();
        Player.Dispose();
        Stems.Dispose();
    }
}
