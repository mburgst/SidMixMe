using Avalonia.Threading;
using SidMixMe.Audio;
using SidMixMe.Library;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Gui;

/// <summary>The open mix with its selection, undo and sound. Used on the UI thread only.</summary>
internal sealed class MixDocument : IDisposable
{
    private const double DefaultSeconds = 180;
    private const int UndoSteps = 100;

    private readonly Settings _settings;
    private readonly C64Roms _roms;
    private readonly List<string> _undo = [], _redo = [];
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string? _before;
    private string _saved;

    public MixDocument(Settings settings)
    {
        _settings = settings;
        _roms = C64Roms.FromFolder(AppFolders.Roms, Path.Combine(AppContext.BaseDirectory, "roms"));
        StemService.Prune(20L << 30);
        Stems = new StemService(_roms, Player.SampleRate);
        _saved = Mix.ToJson();
        // A rendering takes a while, so it waits until the last change has settled.
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            Stems.Keep(Mix.Clips);
            Player.Plan = MixPlan.Create(Mix, Stems);
            Changed?.Invoke();
        };
        Stems.Changed += () => Dispatcher.UIThread.Post(() => { if (!_settle.IsEnabled) _settle.Start(); });
    }

    public Mix Mix { get; private set; } = new();
    public StemService Stems { get; }
    public Player Player { get; } = new();
    public string? FilePath { get; private set; }
    public string? SelectedId { get; private set; }
    public Clip? Selected => Mix.Clips.FirstOrDefault(c => c.Id == SelectedId);
    public bool IsModified => Mix.ToJson() != _saved;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Anything that is shown may have changed.</summary>
    public event Action? Changed;
    public event Action<string>? Failed;

    public void Select(Clip? clip)
    {
        SelectedId = clip?.Id;
        Changed?.Invoke();
    }

    // ---- editing -------------------------------------------------------------

    /// <summary>Starts a change that comes in many steps, such as dragging; it is undone as one.</summary>
    public void Begin() => _before ??= Mix.ToJson();

    /// <summary>To be called after each step.</summary>
    public void Touch()
    {
        Player.Plan = MixPlan.Create(Mix, Stems.Peek);
        _settle.Stop();
        _settle.Start();
        Changed?.Invoke();
    }

    public void End()
    {
        if (_before is not null && _before != Mix.ToJson())
        {
            _undo.Add(_before);
            if (_undo.Count > UndoSteps)
                _undo.RemoveAt(0);
            _redo.Clear();
        }
        _before = null;
        Touch();
    }

    public void Edit(Action change)
    {
        Begin();
        change();
        End();
    }

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    private void Step(List<string> from, List<string> to)
    {
        if (from.Count == 0 || _before is not null)
            return;
        to.Add(Mix.ToJson());
        Mix = Mix.FromJson(from[^1]);
        from.RemoveAt(from.Count - 1);
        // The step may lie before the analysis was done. The recording is still there.
        foreach (Clip clip in Mix.Clips.Where(c => c.Bpm is null && c.Key is null))
            Analyse(clip);
        Touch();
    }

    // ---- tunes ---------------------------------------------------------------

    public static double SongLength(Settings settings, byte[] sid, int song)
    {
        string? database = settings.HvscFolder is { } root ? Path.Combine(root, "DOCUMENTS", "Songlengths.md5") : null;
        try { return Math.Clamp(SongLengths.Lookup(database, sid, song) ?? DefaultSeconds, 1, 3600); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DefaultSeconds; }
    }

    /// <summary>Adds a tune. Without a place it goes to the end of the mix, overlapping a little.</summary>
    public void Add(string file, double? start = null, int? lane = null) => Try(() =>
    {
        byte[] data = StemService.ReadSid(file);
        SidFile info = SidFile.Parse(data);
        double length = SongLength(_settings, data, info.StartSong);
        Clip? last = Mix.Clips.MaxBy(MixPlan.EndOf);
        double overlap = last is null ? 0 : Math.Min(10, (last.Out - last.In) / 4);
        var clip = new Clip
        {
            File = file, Song = info.StartSong, Length = length, Out = length, Author = info.Author,
            Title = info.Title.Length > 0 ? info.Title : Path.GetFileNameWithoutExtension(file),
            Start = Math.Max(0, start ?? (last is null ? 0 : MixPlan.EndOf(last) - overlap)),
            Lane = lane ?? (last is null ? 0 : last.Lane == 0 ? 1 : 0),
            Tracks = [.. Enumerable.Range(0, info.Chips * Clip.TracksPerChip).Select(_ => new Track())]
        };
        Edit(() => Mix.Clips.Add(clip));
        Select(clip);
        Analyse(clip);
    });

    public void ChangeSong(Clip clip, int song) => Try(() =>
    {
        double length = SongLength(_settings, StemService.ReadSid(clip.File), song);
        Edit(() =>
        {
            (clip.Song, clip.Length, clip.In, clip.Out) = (song, length, 0, length);
            (clip.Loop, clip.Bpm, clip.Key, clip.FirstBeat) = (null, null, null, 0);
            foreach (Curve curve in clip.Curves)
                curve.Points.Clear();
            foreach (Track track in clip.Tracks)
                (track.Loop, track.Volume) = (null, new Curve());
        });
        Analyse(clip);
    });

    /// <summary>Enough for beat and key, and there long before a whole tune is recorded.</summary>
    private const double AnalysedSeconds = 90;

    private readonly HashSet<string> _analysing = [];

    public bool IsAnalysing(Clip clip) => _analysing.Contains(clip.Id);

    /// <summary>Finds tempo and key in the background. That is no edit and cannot be undone.</summary>
    private async void Analyse(Clip clip)
    {
        int song = clip.Song;
        _analysing.Add(clip.Id);
        try
        {
            SidRecording recording = await Stems.Record(clip.File, song, Math.Min(clip.Length, AnalysedSeconds));
            TuneAnalysis found = await Task.Run(() => TuneAnalysis.Of(recording));
            // Undo may have replaced the object meanwhile.
            if (Mix.Clips.FirstOrDefault(c => c.Id == clip.Id) is { } current && current.Song == song)
            {
                (current.Bpm, current.FirstBeat, current.Key) = (found.Bpm, found.FirstBeat, found.Key);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Failed?.Invoke($"{clip.Title}: {e.Message}");
        }
        _analysing.Remove(clip.Id);
        Changed?.Invoke();
    }

    public void Remove(Clip clip) => Edit(() => Mix.Clips.Remove(clip));

    public void Duplicate(Clip clip)
    {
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
        if (clip.Bpm is not double own || Leader(clip) is not { Bpm: double bpm } leader)
            return;
        double heard = new TimeMap(leader.Speed, leader.Tempo).ToHeard(leader.In) + clip.Start - leader.Start;
        var time = new TimeMap(leader.Speed, leader.Tempo);
        double target = bpm * time.TempoAt(Math.Clamp(time.ToArranged(heard), leader.In, leader.Out));
        double speed = target / own;
        // Double and half time fit as well; the smallest change wins.
        while (speed > Math.Sqrt(2)) speed /= 2;
        while (speed < Math.Sqrt(0.5)) speed *= 2;
        Edit(() =>
        {
            clip.Speed = speed;
            clip.Start = Math.Max(0, Beats.Align(clip, clip.Start, leader) ?? clip.Start);
        });
    }

    // ---- playing ---------------------------------------------------------------

    public void Audition(string file, int song = 0) => Try(() =>
    {
        byte[] data = StemService.ReadSid(file);
        _ = SidFile.Parse(data);
        Player.Audition(data, song, _roms);
    });

    // ---- files -----------------------------------------------------------------

    public void New()
    {
        Player.Stop();
        Reset(new Mix(), null);
    }

    public bool Open(string path) => Try(() =>
    {
        Mix mix = Mix.FromJson(File.ReadAllText(path));
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (Clip clip in mix.Clips)
        {
            // A tune that lay beside the mix may have moved with it.
            string beside = Path.Combine(folder, Path.GetFileName(clip.File.Replace('\\', '/')));
            if (!File.Exists(clip.File) && File.Exists(beside))
                clip.File = beside;
        }
        Player.Stop();
        Reset(mix, path);
    });

    public bool Save(string path) => Try(() =>
    {
        string json = Mix.ToJson(), temporary = path + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, path, overwrite: true);
        (FilePath, _saved) = (path, json);
        Changed?.Invoke();
    });

    private void Reset(Mix mix, string? path)
    {
        _before = null;
        _undo.Clear();
        _redo.Clear();
        (Mix, FilePath, SelectedId) = (mix, path, null);
        _saved = mix.ToJson();
        Touch();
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
        Player.Dispose();
        Stems.Dispose();
    }
}
