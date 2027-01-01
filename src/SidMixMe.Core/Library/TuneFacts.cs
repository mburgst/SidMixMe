using System.Collections.Concurrent;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Library;

public sealed record TuneFact(double? Bpm, string? Key);

/// <summary>Background browser scans and full setlist analysis share a persistent
/// cache. Looking up browser results, even for an entire library, involves no I/O.</summary>
public sealed class TuneFacts : IDisposable
{
    private sealed class Songs(string content, int start)
    {
        public readonly string Content = content;
        public readonly int Start = start;
        // Most files contain just one song. Avoid one lock per logical CPU for
        // each of tens of thousands of tune entries.
        public readonly ConcurrentDictionary<int, (TuneFact? Fact, double? Energy)> Known = new(1, 1);
    }

    private sealed record Request(string File, int Song);
    private readonly AnalysisCache _cache;
    internal AnalysisCache Cache => _cache;
    internal async Task ClearCache()
    {
        await _cache.Loaded.ConfigureAwait(false);
        _cache.Clear();
        _restore = false;
        _songs.Clear();
        lock (_changed)
        {
            _changed.Clear();
            Interlocked.Increment(ref _revision);
        }
        _wake.Set();
    }
    private volatile bool _restore = true;
    private readonly ConcurrentDictionary<string, Songs> _songs = new();
    private readonly Func<byte[], int, double> _length;
    private readonly StemService _stems;
    private readonly SemaphoreSlim _details = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 6));
    private readonly CancellationTokenSource _stop;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile Request[] _wanted = [];
    private Request? _selected;

    private long _revision;
    private readonly Queue<string> _changed = new();
    internal volatile bool DeferBackground;

    // A search that was cancelled stays replayable. Gaps after clearing or
    // overrunning the bounded history mean the caller must rebuild its order.
    internal HashSet<string>? ChangesSince(long revision, out long through)
    {
        lock (_changed)
        {
            through = _revision;
            long delta = through - revision;
            if (delta < 0 || delta > _changed.Count) return null;
            return delta == 0 ? [] : [.. _changed.TakeLast((int)delta)];
        }
    }
    internal long Revision => Interlocked.Read(ref _revision);
    public event Action<string>? Found;
    private void Notify(string file)
    {
        lock (_changed)
        {
            if (_changed.Count == 8192) _changed.Dequeue();
            _changed.Enqueue(file);
            Interlocked.Increment(ref _revision);
        }
        Found?.Invoke(file);
    }
    public Func<string, int, double?>? SavedBpm { get; set; }
    internal LibraryScan Scanner { get; }
    internal volatile bool BrowserBusy;

    public TuneFacts(StemService stems, Func<byte[], int, double> length, CancellationToken cancel)
    {
        _stems = stems;
        _cache = new AnalysisCache(stems.MachineId);
        _length = length;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Scanner = new LibraryScan(MeasureSong, _stop.Token);
        _thread = new Thread(Run) { IsBackground = true, Name = "SidMixMe browser analysis", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Want(IReadOnlyList<string> files)
    {
        _wanted = [.. files.Select(file => new Request(file, 0))];
        _wake.Set();
    }

    public void Want(IReadOnlyList<string> files, IReadOnlyDictionary<string, int> songs)
    {
        _wanted = [.. files.Select(file => new Request(file, songs.GetValueOrDefault(file)))];
        _wake.Set();
    }

    internal void WantSongs(IEnumerable<(string File, int Song)> songs)
    {
        _wanted = [.. songs.Select(s => new Request(s.File, s.Song))];
        _wake.Set();
    }

    public void Want(string file, int song)
    {
        Interlocked.Exchange(ref _selected, new(file, song));
        _wake.Set();
    }

    public TuneFact? Get(string file, int song = 0)
    {
        if (!_songs.TryGetValue(file, out Songs? index)) return null;
        if (song == 0) song = index.Start;
        var known = index.Known.GetValueOrDefault(song).Fact;
        return SavedBpm?.Invoke(index.Content, song) is double bpm ? new(bpm, known?.Key) : known;
    }

    internal string? Content(string file) => _songs.GetValueOrDefault(file)?.Content;

    internal double? Energy(string file, int song) => _songs.TryGetValue(file, out var index)
        ? index.Known.GetValueOrDefault(song == 0 ? index.Start : song).Energy : null;

    // Enumerate only measured songs. Expanding a bridge search must never
    // turn into an implicit scan of all subtunes in the collection.
    internal IEnumerable<int> BridgeSongs(string file, int preferred, bool includeMeasured)
    {
        _songs.TryGetValue(file, out var index);
        if (preferred == 0 && index is not null) preferred = index.Start;
        yield return preferred;
        if (includeMeasured && index is not null)
            foreach (var pair in index.Known)
                if (pair.Key != preferred) yield return pair.Key;
    }

    private async Task<bool> MeasureSong(string file, byte[] data, int song)
    {
        await _cache.Loaded.ConfigureAwait(false);
        bool reused = true;
        await Read(file, song, null, null, data, () => reused = false).ConfigureAwait(false);
        return reused;
    }

    /// <summary>For undo inside the same document. Opening a file and building
    /// the mix always recheck its bytes through Analyse.</summary>
    internal TuneAnalysis? Peek(Clip clip) => _songs.TryGetValue(clip.File, out Songs? index)
        ? _cache.Peek(new(index.Content, clip.Song == 0 ? index.Start : clip.Song, clip.Length, true, clip.Sound?.Reduced)) : null;

    /// <summary>Run off the UI thread. Always identify the current bytes, including
    /// replacements with identical names, sizes and timestamps.</summary>
    internal Task<TuneAnalysis> Analyse(string file, int song, double length, ChipSound? sound,
        Action<TuneAnalysis>? gridReady = null, Action<TuneAnalysis>? provisional = null) =>
        Read(file, song, length, sound?.Reduced, gridReady: gridReady, provisional: provisional);

    internal Task<TuneAnalysis> GridFor(string file, int song) => Read(file, song, null, null);

    private Task<TuneAnalysis> Read(string file, int song, double? length, ChipSound? sound,
        byte[]? provided = null, Action? scanned = null, Action<TuneAnalysis>? gridReady = null,
        Action<TuneAnalysis>? provisional = null)
    {
        _stop.Token.ThrowIfCancellationRequested();
        byte[] data = provided ?? StemService.ReadSid(file);
        int start = SidFile.Parse(data).StartSong;
        if (song == 0) song = start;
        string hash = _stems.Identify(file, data);
        Songs index = _songs.AddOrUpdate(file, _ => new(hash, start), (_, old) => old.Content == hash ? old : new(hash, start));
        double seconds = length ?? _length(data, song), scan = Math.Min(seconds, TuneAnalysis.GridSeconds);
        var grid = new AnalysisCache.Key(hash, song, scan, false, null);

        TaskCompletionSource<SidRecording>? first = null, gridSource = null;
        void Partial(SidRecording part)
        {
            if (part.Seconds < 31) first?.TrySetResult(part);
            else gridSource?.TrySetResult(part);
        }
        var recording = new Lazy<Task<SidRecording>>(() => _stems.Record(file, song, length ?? scan, data,
            first is not null || gridSource is not null ? Partial : null, hash));
        async Task<TuneAnalysis> FindGrid()
        {
            bool ParallelGrid() => _stems.RenderThreads > 1 &&
                _stems.Profile is RenderProfile.Balanced or RenderProfile.Performance;
            scanned?.Invoke();
            if (provisional is not null && scan > 30) first = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (length > scan) gridSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // A warm capture or a render already in progress may provide the
            // finished recording directly. Never wait for a missed checkpoint.
            if (first is not null && await Task.WhenAny(first.Task, recording.Value).ConfigureAwait(false) == first.Task)
            {
                _stop.Token.ThrowIfCancellationRequested();
                var rough = TuneAnalysis.Of(first.Task.Result, _stop.Token, ParallelGrid()) with { ContentId = hash };
                first = null;
                provisional!(rough);
            }
            // A whole-folder scan must not evict playback recordings from RAM.
            SidRecording source;
            if (provided is not null) source = _stems.RecordForScan(data, song, scan, _stop.Token);
            else if (gridSource is not null && await Task.WhenAny(gridSource.Task, recording.Value).ConfigureAwait(false) == gridSource.Task)
                source = gridSource.Task.Result;
            else source = await recording.Value.ConfigureAwait(false);
            gridSource = null;
            _stop.Token.ThrowIfCancellationRequested();
            long until = source.StartCycle + (long)Math.Round(scan * source.CpuHz);
            return TuneAnalysis.Of(source.With(source.Writes, Math.Min(until, source.EndCycle)), _stop.Token, ParallelGrid());
        }

        async Task<TuneAnalysis> FindFull()
        {
            TuneAnalysis beat = await _cache.Find(file, grid, FindGrid).ConfigureAwait(false);
            _stop.Token.ThrowIfCancellationRequested();
            PublishFact(beat);
            gridReady?.Invoke(beat);
            SidRecording source = await recording.Value.ConfigureAwait(false);
            await _details.WaitAsync(_stop.Token).ConfigureAwait(false);
            // Share the adaptive playback budget with stem renders. The pool
            // re-evaluates it every 100 ms of emulated audio, even mid-tune.
            try
            {
                var ready = _stems.VerifiedOriginal(hash, song, seconds, sound);
                SidRecording configured = source.With(sound);
                using var shared = ready == null ? _stems.ShareOriginal(hash, song, seconds, configured, false) : null;
                return beat.Measure(configured, _stop.Token, budget: _stems.Budget, verified: ready, shared: shared);
            }
            finally { _details.Release(); }
        }

        async Task<TuneAnalysis> Upgrade(TuneAnalysis old)
        {
            if (old.Bpm is null) return old;
            _stop.Token.ThrowIfCancellationRequested();
            PublishFact(old);
            gridReady?.Invoke(old);
            SidRecording source = await recording.Value.ConfigureAwait(false);
            await _details.WaitAsync(_stop.Token).ConfigureAwait(false);
            try { return old with { Patterns = DjPatterns.Measure(source.With(sound), old, _stop.Token) }; }
            finally { _details.Release(); }
        }

        async Task<TuneAnalysis> Publish()
        {
            TuneAnalysis result = length is null
                ? await _cache.Find(file, grid, FindGrid, requireEnergy: provided != null).ConfigureAwait(false)
                : await _cache.Find(file, new(hash, song, seconds, true, sound), FindFull, upgrade: Upgrade).ConfigureAwait(false);
            PublishFact(result);
            return result;
        }

        void PublishFact(TuneAnalysis result)
        {
            var fact = (new TuneFact(result.Bpm, result.Key), result.GridEnergy ?? result.Sections?.Items.Average(s => s.Energy));
            if (index.Known.GetValueOrDefault(song) != fact)
            {
                index.Known[song] = fact;
                Notify(file);
            }
        }
        return Publish();
    }

    private void Scan(string file, int song)
    {
        try { Read(file, song, null, null).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            if (_songs.TryRemove(file, out _)) Notify(file);
        }
    }

    // One SID can have hundreds of songs. Read and verify it once per path
    // before attaching cached browser results, even if its timestamp matches.
    private void Restore(AnalysisCache.FileSongs entry)
    {
        try
        {
            byte[] data = StemService.ReadSid(entry.File);
            string hash = _stems.Identify(entry.File, data);
            if (hash != entry.Content) return;
            Attach(entry, SidFile.Parse(data).StartSong, song => _length(data, song));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException) { }
    }

    internal void Attach(AnalysisCache.FileSongs entry, int start, Func<int, double> length)
    {
        var songs = new Songs(entry.Content, start);
        foreach (var item in entry.Items)
            if (item.Seconds == Math.Min(length(item.Song), TuneAnalysis.GridSeconds))
                songs.Known[item.Song] = (new(item.Grid.Bpm, item.Grid.Key), item.Grid.GridEnergy);
        if (songs.Known.IsEmpty || !_restore) return;
        if (_songs.TryAdd(entry.File, songs)) Notify(entry.File);
        else if (_songs.TryGetValue(entry.File, out var existing) && existing.Content == entry.Content)
        {
            bool changed = false;
            foreach (var pair in songs.Known) changed |= existing.Known.TryAdd(pair.Key, pair.Value);
            if (changed) Notify(entry.File);
        }
    }

    private void Run()
    {
        // Reattach all known paths for filtering, even those outside the displayed
        // page. Give visible results and the selected subtune first choice.
        var known = _cache.Loaded.GetAwaiter().GetResult();
        int restored = 0;
        bool NextKnown()
        {
            if (!_restore) known.Clear();
            if (restored >= known.Count) return false;
            Restore(known[restored++]);
            if (restored == known.Count) known.Clear();
            return true;
        }
        while (!_stop.IsCancellationRequested)
        {
            Request[] wanted = _wanted;
            BrowserBusy = wanted.Length > 0;
            for (int i = 0; i < wanted.Length; i++)
            {
                if (_stop.IsCancellationRequested || wanted != _wanted) break;
                if (Interlocked.Exchange(ref _selected, null) is { } song)
                    Scan(song.File, song.Song);
                if (DeferBackground) _wake.WaitOne(120);
                // A long queue of unknown search hits must not hide previously
                // measured tunes from the filter until every new scan finishes.
                for (int n = 0; n < 64 && !_stop.IsCancellationRequested && wanted == _wanted && NextKnown(); n++) { }
                Scan(wanted[i].File, wanted[i].Song);
            }
            BrowserBusy = false;
            while (!_stop.IsCancellationRequested && wanted == _wanted)
            {
                if (Interlocked.Exchange(ref _selected, null) is { } song)
                    Scan(song.File, song.Song);
                else if (DeferBackground)
                    _wake.WaitOne(150);
                else if (!NextKnown())
                    _wake.WaitOne();
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        Scanner.Dispose();
        _wake.Set();
        if (_thread.Join(3000))
            _wake.Dispose();
    }
}
