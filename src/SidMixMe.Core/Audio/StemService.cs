using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <param name="Sound">What can be played now; null until the first rendering starts, and growing while it runs.</param>
/// <param name="IsExact">Sound has the clip's tempo, loops and pitch already in it, and runs in heard time.</param>
/// <param name="IsFinal">Nothing better is on its way.</param>
public sealed record ClipSound(StemSet? Sound, bool IsExact, bool IsFinal, double Progress, string? Error)
{
    // Exact tempo renders can have different, previously cached end margins.
    internal string? ArrangedKey { get; init; }
}

/// <summary>Counts distinct original and transformed renderings, including cache hits.</summary>
public readonly record struct RenderStatus(int Ready, int Running, int Queued, int Failed, long CacheBytes, long RecordingBytes)
{
    public int Total => Ready + Running + Queued + Failed;
    public bool HasLiveAudio { get; init; }
}

/// <summary>
/// Renders what the clips need in the background. Until a new tempo or pitch is
/// ready, the player can already use the original.
/// </summary>
public sealed class StemService : IDisposable
{
    internal const int FormatVersion = 5;
    private readonly C64Roms _roms;
    private readonly int _sampleRate;
    private readonly string _folder = AppFolders.Cache;
    private readonly StemCache _cache;
    private readonly RecordingCache _diskRecordings;
    private readonly string _machine;
    internal string AuditionEngine => FormattableString.Invariant($"{_machine}-{_sampleRate}-v{FormatVersion}");
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<string, Job> _jobs = [];
    private readonly Task?[] _workers = new Task?[2];
    private Task? _overviewReader;
    private readonly RenderPriority _priority = new();
    private readonly RenderBudget _budget = new();
    internal readonly OriginalPcm Mixed = new();
    private readonly Dictionary<string, int> _exports = [];
    private readonly Dictionary<object, HashSet<string>> _previews = [];
    private HashSet<string>? _wanted;
    private RenderSlot[] _timeline = [];

    private sealed class Job(string key, Clip clip, bool arranged, Job? original)
    {
        public readonly string Key = key;
        public readonly bool Arranged = arranged;
        public readonly Job? Original = original;
        public readonly List<RenderSlot> Places = [];
        public Clip? Source = clip.Copy();
        public CancellationTokenSource? Running;
        public StemSet? Result, Live, Overview;
        public bool LookedForOverview;
        public double Progress;
        public string? Error;
    }

    public StemService(C64Roms roms, int sampleRate, long cacheBytes = 20L << 30)
    {
        _roms = roms;
        _sampleRate = sampleRate;
        _cache = new StemCache(_folder, key => { lock (_gate) return _jobs.ContainsKey(key); });
        _diskRecordings = new RecordingCache(_folder, _cache, roms);
        _machine = _diskRecordings.MachineId[..24];
        CacheBytes = cacheBytes;
    }

    public long CacheBytes { get => _cache.Limit; set => _cache.Limit = value; }
    public int RecordingHits => _diskRecordings.Hits;
    public string MachineId => _machine;

    internal Task ClearCache(bool registers)
    {
        if (registers)
        {
            lock (_gate)
            {
                foreach (var key in _recordings.Where(pair => pair.Value.Finished).Select(pair => pair.Key).ToArray())
                    DropRecording(key);
            }
        }
        else Mixed.Clear();
        return _cache.Clear(registers);
    }
    public RenderProfile Profile { get => _budget.Profile; set => _budget.Profile = value; }
    public int RenderThreads => _budget.Limit;
    internal RenderBudget Budget => _budget;
    public void ObservePlayback(bool playing, bool pressure) => _budget.Observe(playing, pressure);

    public RenderStatus Status
    {
        get
        {
            lock (_gate)
            {
                int ready = 0, running = 0, failed = 0;
                bool live = false;
                foreach (Job job in _jobs.Values)
                {
                    live |= job.Live is not null;
                    if (job.Result is not null) ready++;
                    else if (job.Error is not null) failed++;
                    else if (job.Running is not null) running++;
                }
                return new(ready, running, _jobs.Count - ready - running - failed, failed, _cache.Bytes, _recordingBytes) { HasLiveAudio = live };
            }
        }
    }

    /// <summary>Updates just the cursor and viewport, without disturbing work already playing.</summary>
    public void Prioritize(double position, double visibleFrom, double visibleTo)
    {
        lock (_gate)
        {
            bool moved = (_priority.VisibleFrom, _priority.VisibleTo) != (visibleFrom, visibleTo);
            (_priority.Position, _priority.VisibleFrom, _priority.VisibleTo) = (position, visibleFrom, visibleTo);
            if (moved) LoadVisible();
        }
    }

    /// <summary>The separate audition player needs no stems. Prefer any matching jobs in the mix.</summary>
    public void Audition(string? file, int song = 0)
    {
        lock (_gate)
            (_priority.Audition, _priority.Song) = (file, song);
    }

    /// <summary>Raised on a background thread when a rendering is done or has failed.</summary>
    public event Action? Changed;

    public static byte[] ReadSid(string path)
    {
        if (path.StartsWith(MixFile.Prefix, StringComparison.Ordinal))
            throw new FileNotFoundException($"{path[MixFile.Prefix.Length..]} was not found. Choose the folder of the collection under Folders…");
        var info = new FileInfo(path);
        return info.Length <= 1 << 20 ? File.ReadAllBytes(path) : throw new InvalidDataException("The file is too large for a SID tune.");
    }

    private readonly record struct Keys(string Original, string Requested, bool Arranged);
    private sealed record Prepared(Keys Keys);
    private readonly ConditionalWeakTable<Clip, Prepared> _prepared = new();

    private Keys KeysOf(Clip clip) => KeysOf(clip, Fingerprint(clip.File));

    private Keys KeysOf(Clip clip, string hash)
    {
        string original = OriginalKey(hash, clip.Song, clip.Length, 0, clip.Sound);
        bool arranged = clip.KeepPitch && clip.ChangesTempo;
        string pitched = clip.Semitones == 0 ? original : OriginalKey(hash, clip.Song, clip.Length, clip.Semitones, clip.Sound);
        return new Keys(original, arranged ? ArrangedKey(clip, pitched) : pitched, arranged);
    }

    // Only deduplicate within a pass. A second pass checks all timestamps again.
    private Keys[] TimelineKeys(IReadOnlyList<Clip> clips, bool keep)
    {
        Dictionary<string, string> files = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        HashSet<string> wanted = [], recordings = [];
        var keys = new Keys[clips.Count];
        for (int i = 0; i < clips.Count; i++)
        {
            Clip c = clips[i];
            if (!files.TryGetValue(c.File, out string? hash))
                files.Add(c.File, hash = Fingerprint(c.File));
            keys[i] = KeysOf(c, hash);
            if (!keep) continue;
            wanted.Add(keys[i].Original);
            wanted.Add(keys[i].Requested);
            recordings.Add(RecordingKey(hash, c.Song, c.Length));
        }
        if (keep)
        {
            LastSourceChecks = files.Count;
            KeepKeys(wanted, recordings);
        }
        return keys;
    }

    internal int LastSourceChecks { get; private set; }

    private enum Request { Inspect, Preview, Final }

    /// <summary>What there is, without starting another tempo or pitch while one is being dragged.</summary>
    public ClipSound Peek(Clip clip) => SoundOf(clip, Request.Preview);
    public ClipSound Get(Clip clip) => SoundOf(clip, Request.Final);

    /// <summary>Report an existing preview, exact sound or error without queueing anything.</summary>
    public ClipSound Inspect(Clip clip) => SoundOf(clip, Request.Inspect);

    /// <summary>A paint callback uses just the keys registered with the plan. No filesystem
    /// metadata, directory enumeration, shape serialisation or job submission on this path.</summary>
    internal ClipSound InspectTimeline(Clip clip, out StemSet? original)
    {
        lock (_gate)
        {
            if (!_prepared.TryGetValue(clip, out Prepared? prepared))
            {
                original = null;
                return new(null, false, false, 0, null);
            }
            Keys keys = prepared.Keys;
            original = _jobs.TryGetValue(keys.Original, out Job? job) ? job.Result ?? job.Live ?? job.Overview : null;
            return RequestSound(clip, keys, Request.Inspect);
        }
    }

    /// <summary>Allow a retry after a transient decoder, disk or source error.</summary>
    public void RetryFailed()
    {
        lock (_gate)
        {
            foreach (var (key, job) in _jobs)
            {
                if (job.Error is null && job.Original?.Error is null || _exports.ContainsKey(key)) continue;
                _pending.Remove(job);
                _jobs.Remove(key);
            }
        }
    }

    private ClipSound SoundOf(Clip clip, Request request)
    {
        Keys keys = KeysOf(clip);
        lock (_gate)
        {
            ClipSound sound = RequestSound(clip, keys, request);
            if (request != Request.Inspect)
                StartWorkers();
            return sound;
        }
    }

    /// <summary>Register a whole timeline before the workers pick their first two clips.</summary>
    internal ClipSound[] Prepare(IReadOnlyList<Clip> clips, bool preview, bool keep = false)
    {
        bool solo = clips.Any(c => c.Solo);
        Keys[] keys = TimelineKeys(clips, keep);
        RenderSlot[] timeline = [.. clips.Select(c => new RenderSlot(c, solo))];
        var sounds = new ClipSound[clips.Count];
        lock (_gate)
        {
            _timeline = timeline;
            foreach (Job job in _jobs.Values)
                job.Places.Clear();
            for (int i = 0; i < clips.Count; i++)
            {
                _prepared.AddOrUpdate(clips[i], new Prepared(keys[i]));
                sounds[i] = RequestSound(clips[i], keys[i], preview ? Request.Preview : Request.Final, timeline[i]);
            }
            LoadVisible();
            StartWorkers();
        }
        return sounds;
    }

    // At most one extra sequential reader. The paint path sees only validated
    // peak data. RequestSound and every audio path still require the PCM digest.
    private void LoadVisible()
    {
        if (_overviewReader is not null || _closing.IsCancellationRequested || _jobs.Count == 0) return;
        bool Visible(Job j) => !j.LookedForOverview && j.Original is null && j.Source is not null &&
            j.Live is null && j.Places.Any(p => p.Start < _priority.VisibleTo && p.End > _priority.VisibleFrom);
        if (!_jobs.Values.Any(Visible)) return;
        _overviewReader = Task.Run(() =>
        {
            while (true)
            {
                Job[] batch;
                lock (_gate)
                {
                    batch = [.. _jobs.Values.Where(Visible).Take(16)];
                    if (batch.Length == 0 || _closing.IsCancellationRequested) { _overviewReader = null; return; }
                    foreach (var j in batch) j.LookedForOverview = true;
                }
                bool changed = false;
                foreach (var j in batch)
                {
                    if (_closing.IsCancellationRequested) break;
                    var waves = StemSet.TryOpen(Path.Combine(_folder, j.Key + ".stems"), displayOnly: true);
                    if (waves is null) continue;
                    lock (_gate)
                    {
                        if (j.Source is null || j.Live is not null) continue;
                        j.Overview = waves;
                        changed = true;
                    }
                }
                if (changed && !_closing.IsCancellationRequested) Changed?.Invoke();
            }
        });
    }

    private ClipSound RequestSound(Clip clip, Keys keys, Request request, RenderSlot? place = null)
    {
        ObjectDisposedException.ThrowIf(_closing.IsCancellationRequested, this);
        if (!_jobs.TryGetValue(keys.Original, out Job? original))
        {
            if (request == Request.Inspect)
                return new(null, false, false, 0, null);
            original = Enqueue(keys.Original, clip, false, null);
        }
        if (place is { } slot)
            original.Places.Add(slot);
        if (!_jobs.TryGetValue(keys.Requested, out Job? requested) && request == Request.Final)
            requested = Enqueue(keys.Requested, clip, keys.Arranged, original);
        if (place is { } exact && requested is not null && requested != original)
            requested.Places.Add(exact);
        if (requested?.Result is { } done)
            return new(done, keys.Arranged, true, 1, null) { ArrangedKey = keys.Arranged ? keys.Requested : null };
        string? error = requested?.Error ?? original.Error;
        Job active = original.Result is null || requested is null ? original : requested;
        return new(original.Result ?? original.Live, false, error is not null, Volatile.Read(ref active.Progress), error);
    }

    /// <summary>Forget obsolete results. Older playback and export plans still own their sounds.</summary>
    public void Keep(IEnumerable<Clip> clips) =>
        TimelineKeys(clips as IReadOnlyList<Clip> ?? clips.ToArray(), true);

    private void KeepKeys(HashSet<string> wanted, HashSet<string> recordings)
    {
        lock (_gate)
        {
            _wanted = wanted;
            DropUnused();
            foreach (var (key, entry) in _recordings)
            {
                // Keep unfinished writes visible to Dispose and to other callers.
                // They can still be released from RAM as soon as the task ends.
                entry.Discard = !recordings.Contains(key);
                if (entry.Discard && entry.Finished) DropRecording(key);
            }
        }
    }

    // A settled timeline can evict a draft while its exact stems are still
    // rendering. Keep only the overlapping sounds until the editor releases them.
    internal void HoldPreview(object owner, IReadOnlyList<Clip>? clips)
    {
        HashSet<string> keys = [];
        if (clips is not null)
            foreach (var clip in clips)
            {
                var pair = KeysOf(clip);
                keys.Add(pair.Original);
                keys.Add(pair.Requested);
            }
        lock (_gate)
        {
            if (clips is null) _previews.Remove(owner);
            else _previews[owner] = keys;
            DropUnused();
        }
    }

    private bool InPreview(string key)
    {
        foreach (var keys in _previews.Values)
            if (keys.Contains(key)) return true;
        return false;
    }

    private void DropUnused()
    {
        if (_wanted is null)
            return;
        bool removed = false;
        foreach ((string key, Job job) in _jobs)
        {
            if (_wanted.Contains(key) || _exports.ContainsKey(key) || InPreview(key))
                continue;
            job.Running?.Cancel();
            _jobs.Remove(key);
            _pending.Remove(job);
            removed = true;
        }
        if (removed && _cache.Bytes > CacheBytes)
            _cache.Refresh();
    }

    /// <summary>Wait until every clip has its final sound.</summary>
    public Task Finish(IReadOnlyList<Clip> clips, Action<double>? progress, CancellationToken cancel) =>
        FinalSounds(clips, progress, cancel);

    /// <summary>Capture the exact sounds while they are protected against concurrent edits.</summary>
    internal async Task<ClipSound[]> FinalSounds(IReadOnlyList<Clip> clips, Action<double>? progress, CancellationToken cancel,
        Action<Dictionary<string, string>>? verified = null, Func<string?[], bool[]?>? select = null)
    {
        cancel.ThrowIfCancellationRequested();
        // Pin already prepared jobs synchronously. A concurrent edit can now release
        // timeline resources without cancelling an export in the verification stage.
        HashSet<string> pinned = [];
        void Pin(Keys pair)
        {
            if (pinned.Add(pair.Original)) _exports[pair.Original] = _exports.GetValueOrDefault(pair.Original) + 1;
            if (pinned.Add(pair.Requested)) _exports[pair.Requested] = _exports.GetValueOrDefault(pair.Requested) + 1;
        }
        lock (_gate)
        {
            foreach (Clip clip in clips)
                if (_prepared.TryGetValue(clip, out Prepared? prepared)) Pin(prepared.Keys);
        }
        try
        {
            // Re-identify source bytes even if a replacement kept its timestamp and
            // size. This also keeps slow storage off the caller's thread.
            Keys[] keys = await Task.Run(() =>
            {
                var sources = verified is null ? null : new Dictionary<string, string>();
                foreach (string path in clips.Select(c => c.File).Distinct())
                {
                    cancel.ThrowIfCancellationRequested();
                    string hash = Identify(path, ReadSid(path));
                    sources?.Add(path, hash);
                }
                if (sources is not null) verified!(sources);
                return clips.Select(KeysOf).ToArray();
            }, cancel).ConfigureAwait(false);
            // The caller can now prove a starting state from the verified bytes and
            // exact render lengths, before requesting a single PCM buffer.
            bool[]? selected = select?.Invoke([.. keys.Select(k => k.Arranged ? k.Requested : null)]);
            lock (_gate)
                for (int i = 0; i < keys.Length; i++)
                    if (selected is null || selected[i]) Pin(keys[i]);
            var sounds = new ClipSound[clips.Count];
            Task? nextProgress = null;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                Task? finished;
                lock (_gate)
                {
                    for (int i = 0; i < clips.Count; i++)
                        sounds[i] = selected is null || selected[i] ? RequestSound(clips[i], keys[i], Request.Final)
                            : new ClipSound(null, true, true, 1, null);
                    StartWorkers();
                    finished = sounds.All(s => s.IsFinal) ? null :
                        (_rendered ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                }
                if (sounds.FirstOrDefault(s => s.Error is not null) is { } failed)
                    throw new InvalidDataException(failed.Error);
                if (finished is null) return sounds;
                if (nextProgress is null || nextProgress.IsCompleted)
                {
                    progress?.Invoke(sounds.Average(s => s.IsFinal ? 1 : s.Progress));
                    nextProgress = Task.Delay(100, cancel);
                }
                await Task.WhenAny(finished, nextProgress).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_gate)
            {
                foreach (string key in pinned)
                    if (--_exports[key] == 0)
                        _exports.Remove(key);
                DropUnused();
            }
        }
    }

    // ---- work queue ----------------------------------------------------------

    private readonly HashSet<Job> _pending = [];
    private TaskCompletionSource? _rendered;

    private Job Enqueue(string key, Clip clip, bool arranged, Job? original)
    {
        Job job = new(key, clip, arranged, original);
        _jobs.Add(key, job);
        _pending.Add(job);
        return job;
    }

    private void StartWorkers()
    {
        if (_pending.Count == 0 || !_pending.Any(j => j.Original is not { Result: null, Error: null }))
            return;
        for (int i = 0; i < _workers.Length; i++)
        {
            int index = i;
            _workers[i] ??= Task.Run(() => Drain(index));
        }
    }

    private Job? Next()
    {
        double next = _priority.NextStart(_timeline);
        Job? best = null;
        var priority = (int.MaxValue, double.PositiveInfinity);
        foreach (Job job in _pending)
        {
            if (job.Original is { Result: null, Error: null })
                continue;
            if (InPreview(job.Key)) return job;
            if (job.Places.Count == 0)
                job.Places.Add(new RenderSlot(job.Source!, false));
            foreach (RenderSlot slot in job.Places)
            {
                var score = _priority.Of(slot, next);
                if (score.CompareTo(priority) < 0)
                    (best, priority) = (job, score);
            }
        }
        return best;
    }

    private async Task Drain(int index)
    {
        while (true)
        {
            Job job;
            lock (_gate)
            {
                if (_closing.IsCancellationRequested || Next() is not { } found)
                {
                    _workers[index] = null;
                    return;
                }
                job = found;
                _pending.Remove(job);
                job.Running = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            }
            StemSet? result = null;
            string? error = job.Original?.Error;
            try
            {
                if (error is null)
                    result = await Run(job, job.Source!, job.Running.Token);
            }
            catch (OperationCanceledException) when (job.Running.IsCancellationRequested) { }
            catch (Exception e) { error = e.Message; }
            finally
            {
                lock (_gate)
                {
                    job.Running.Dispose();
                    job.Running = null;
                    job.Source = null;
                    job.Live = null;
                    job.Overview = null;
                    job.Result = result;
                    job.Error = error;
                    // Wake all final-sound waiters immediately at the end of
                    // the batch, without rescanning a large list on every job.
                    if (_rendered is not null && (_pending.Count == 0 || error != null))
                    {
                        _rendered.TrySetResult();
                        _rendered = null;
                    }
                }
            }
            if (!_closing.IsCancellationRequested)
                Changed?.Invoke();
        }
    }

    private async Task<StemSet> Run(Job job, Clip clip, CancellationToken cancel)
    {
        string path = Path.Combine(_folder, job.Key + ".stems");
        if (StemSet.TryOpen(path) is { } cached)
        {
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return cached;
        }

        cancel.ThrowIfCancellationRequested();
        byte[] sid = ReadSid(clip.File);
        string identity = Identify(clip.File, sid);
        SidRecording recording = (await Record(clip.File, clip.Song, clip.Length, sid, knownHash: identity).WaitAsync(cancel)).With(clip.Sound?.Reduced);
        cancel.ThrowIfCancellationRequested();
        Func<SidRecording, int?, SidRecording>? arrange = null;
        if (job.Arranged)
        {
            double end = double.Parse(job.Key[(job.Key.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);
            var time = new TimeMap(clip.Speed, clip.Tempo);
            // A saved clip can omit voices with default settings. As in
            // MixPlan.Create, these voices follow the common arrangement.
            arrange = (source, track) => SidArranger.Apply(source,
                Arrangement.Of(clip, track is int t ? clip.Tracks.ElementAtOrDefault(t)?.Loop : null).Until(end), time, clip.Semitones);
        }
        else if (job.Original is not null)
            arrange = (source, _) => SidArranger.Apply(source, [new Piece(0, clip.Length, 0)], new TimeMap(1, new Curve()), clip.Semitones);

        // Join an active or completed full analysis even if the editor
        // assigned transposition or a loop to a later, separate render job.
        // Do not fill the pool for exports and already measured tunes.
        bool create;
        lock (_gate) create = clip.Analysis == null && !_exports.ContainsKey(job.Key);
        using var shared = arrange == null ? ShareOriginal(identity, clip.Song, clip.Length, recording, true, create) : null;
        StemData data = SidStems.Render(recording, _sampleRate, arrange,
            job.Arranged ? track => clip.Tracks.ElementAtOrDefault(track)?.Loop is not null : null, done => Volatile.Write(ref job.Progress, done), cancel,
            live =>
            {
                lock (_gate)
                    job.Live = new StemSet(live);
                Changed?.Invoke();
            }, _budget, shared);
        cancel.ThrowIfCancellationRequested();
        StemSet result = StemSet.Save(path, data);
        _ = _cache.Refresh();
        return result;
    }

    // ---- shared SID recordings ----------------------------------------------

    internal long RecordingBudget { get; init; } = 64L << 20;
    private readonly Dictionary<string, Recording> _recordings = [];
    private long _recordingBytes, _sequence;

    private sealed class Recording
    {
        public Task<SidRecording> Task = null!;
        public long Bytes, LastUsed;
        public bool Discard, Finished;
    }

    private static string RecordingKey(string fingerprint, int song, double length) =>
        FormattableString.Invariant($"{fingerprint}-{song}-{length:R}");

    public Task<SidRecording> Record(string file, int song, double length) => Record(file, song, length, ReadSid(file));

    internal SidRecording RecordForScan(byte[] data, int song, double seconds, CancellationToken cancel) =>
        SidRecording.Record(data, song, seconds, _roms, cancel);

    // An analysis has already read and identified the SID. Record precisely those bytes.
    internal Task<SidRecording> Record(string file, int song, double length, byte[] data,
        Action<SidRecording>? progress = null, string? knownHash = null)
    {
        string key = RecordingKey(knownHash ?? Identify(file, data), song, length);
        lock (_gate)
        {
            _closing.Token.ThrowIfCancellationRequested();
            if (!_recordings.TryGetValue(key, out Recording? entry))
            {
                _recordings.Add(key, entry = new Recording());
                entry.Task = Task.Run(() =>
                {
                    SidRecording? result = null;
                    try { return result = _diskRecordings.Get(data, song, length, _closing.Token, progress); }
                    finally
                    {
                        lock (_gate)
                        {
                            if (_recordings.GetValueOrDefault(key) == entry)
                                Retain(key, entry, result);
                        }
                    }
                });
            }
            entry.Discard = false;
            entry.LastUsed = ++_sequence;
            return entry.Task;
        }
    }

    private void Retain(string key, Recording entry, SidRecording? result)
    {
        entry.Finished = true;
        if (result is null || entry.Discard)
        {
            DropRecording(key);
            return;
        }
        long bytes = result.Writes.LongLength * Unsafe.SizeOf<SidWrite>();
        if (bytes > RecordingBudget)
        {
            DropRecording(key);
            return;
        }
        entry.Bytes = bytes;
        _recordingBytes += bytes;
        while (_recordingBytes > RecordingBudget)
            DropRecording(_recordings.Where(p => p.Value.Bytes > 0).MinBy(p => p.Value.LastUsed).Key);
    }

    private void DropRecording(string key)
    {
        _recordingBytes -= _recordings[key].Bytes;
        _recordings.Remove(key);
    }

    // ---- names of the cache files --------------------------------------------

    private readonly ConcurrentDictionary<string, (long Size, DateTime Written, string Hash)> _fingerprints = new();

    private string Fingerprint(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (_fingerprints.TryGetValue(file, out var saved) && info.Length == saved.Size && info.LastWriteTimeUtc == saved.Written)
                return saved.Hash;
            return Identify(file, ReadSid(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            _fingerprints.TryRemove(file, out _);
            return "missing";
        }
    }

    // Refresh on every explicit analysis, even for replacements preserving the timestamp.
    internal string Identify(string file, byte[] data)
    {
        string hash = Convert.ToHexStringLower(MD5.HashData(data));
        _fingerprints[file] = (data.LongLength, File.GetLastWriteTimeUtc(file), hash);
        SidMixMe.Library.ContentIndex.Current.Observe(file, hash, data.Length);
        return hash;
    }

    private static string Text(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);



    private string OriginalKey(string hash, int song, double length, double semitones, ChipSound? settings)
    {
        return $"{hash}-{song}-{Text(length)}-{Text(semitones)}-{_sampleRate}-v{FormatVersion}-{_machine}{SoundName(settings)}";
    }

    private static string SoundName(ChipSound? settings) =>
        settings?.Reduced is { } custom ? "-" + ShortHash(JsonSerializer.Serialize(custom)) : "";

    internal OriginalPcm.Lease? ShareOriginal(string hash, int song, double length,
        SidRecording source, bool playback, bool create = true)
    {
        if (_sampleRate != LoudnessMeter.Rate) return null;
        string key = OriginalKey(hash, song, length, 0, source.Sound);
        return Mixed.Acquire($"{key}-{source.StartCycle}-{source.EndCycle}", source, playback, create);
    }

    // Only completed, checksum-verified PCM at native tempo, pitch and sampling
    // rate. Neither live tracks nor waveform previews are valid for analysis.
    internal StemSet? VerifiedOriginal(string hash, int song, double length, ChipSound? settings)
    {
        if (_sampleRate != LoudnessMeter.Rate) return null;
        string key = OriginalKey(hash, song, length, 0, settings);
        lock (_gate)
            if (_jobs.TryGetValue(key, out var job)) return job.Result;
        return StemSet.TryOpen(Path.Combine(_folder, key + ".stems"));
    }

    private static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24].ToLowerInvariant();

    private static string Shape(Clip clip) => JsonSerializer.Serialize(new
    {
        clip.Speed, Points = PlaybackShape.Points(clip.Tempo), clip.Loop,
        Loops = clip.Tracks.Select(t => PlaybackShape.Loop(t.Loop))
    });

    /// <summary>What .NET prepares when it is used for the first time takes a tenth of a second.</summary>
    public static void WarmUp(Clip clip) => _ = ShortHash(Shape(clip)) + Convert.ToHexString(MD5.HashData([0])) + SoundName(clip.Sound);

    private string ArrangedKey(Clip clip, string pitched)
    {
        string shape = Shape(clip);
        string name = pitched + "-" + ShortHash(shape);
        return $"{name}-{Text(EndFor(name, clip))}";
    }

    private const double EndStep = 30, EndMargin = 5;
    private readonly Dictionary<string, List<double>> _ends = [];

    /// <summary>
    /// How far a rendering has to go. What was cut off at the end is left out, but for a
    /// little room to move the end; one that goes further is used when there is one.
    /// </summary>
    private double EndFor(string name, Clip clip)
    {
        double all = Math.Max(clip.ArrangedLength, clip.Out);
        double wanted = Math.Min(all, Math.Ceiling((clip.Out + EndMargin) / EndStep) * EndStep);
        lock (_ends)
        {
            if (!_ends.TryGetValue(name, out List<double>? ends))
            {
                ends = [];
                if (Directory.Exists(_folder))
                {
                    foreach (string file in Directory.EnumerateFiles(_folder, name + "-*.stems"))
                    {
                        if (double.TryParse(Path.GetFileNameWithoutExtension(file)[(name.Length + 1)..], CultureInfo.InvariantCulture, out double end))
                            ends.Add(end);
                    }
                }
                _ends[name] = ends;
            }
            // As text the length loses its last digits.
            double[] enough = [.. ends.Where(e => e >= Math.Min(wanted, clip.Out) - 1e-5)];
            if (enough.Length > 0)
                return enough.Min();
            ends.Add(wanted);
            return wanted;
        }
    }

    /// <summary>One-off cleanup for callers without an active service.</summary>
    public static void Prune(long maxBytes) => StemCache.Prune(AppFolders.Cache, maxBytes, _ => false);

    public void Dispose()
    {
        _closing.Cancel();
        DjAuditionCache.Close(this);
        Task[] workers;
        lock (_gate)
        {
            workers = [.. _workers.OfType<Task>(), .. _recordings.Values.Select(r => r.Task), _overviewReader ?? Task.CompletedTask];
            _pending.Clear();
            _jobs.Clear();
            _recordings.Clear();
            _recordingBytes = 0;
        }
        // The native code must be out of its buffers before the process goes on.
        try { Task.WaitAll(workers, 5000); } catch (AggregateException) { }
        _cache.Refresh().Wait(1000);
        Mixed.Clear();
        SidMixMe.Library.ContentIndex.Current.Flush();
    }
}
