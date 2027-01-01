using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal enum ExportState { Queued, Running, Paused, Complete, Cancelled, Failed, Interrupted }

internal sealed record SavedExport(string Path, string Snapshot, AudioExportOptions Options, ExportFiles.Stamp? Original,
    ExportState State, DateTime Queued, TimeSpan Active, long Bytes, string? Error, Dictionary<string, ExportFiles.Stamp>? Outputs,
    Dictionary<string, string>? Sources = null, Guid Recovery = default, string? Machine = null, double WorkSeconds = 0,
    string? SnapshotId = null);

internal sealed record ExportStatus(ExportState State, string Stage, double Fraction, TimeSpan Active, TimeSpan? Remaining,
    string Timings, MasterReport? Report, string? Error)
{
    internal bool Pending => State is ExportState.Running or ExportState.Paused or ExportState.Queued;
}

/// <summary>One snapshot of the editor. Pause and resume preserve encoder state and partial files.</summary>
internal sealed class AudioExportJob(SavedExport saved, Action persist, string? recoveryFolder = null)
{
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _run = new(true);
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = new();
    private readonly Dictionary<string, TimeSpan> _phases = [];
    private ExportState _state = saved.State;
    private double _fraction = saved.State == ExportState.Complete ? 1 : 0;
    private string _stage = saved.State == ExportState.Complete ? "Export complete" : "Waiting";
    private TimeSpan _phaseStart;
    private MasterReport? _report;
    private string? _error = saved.Error;
    private bool _started, _suspend;

    public string Path => saved.Path;
    public AudioExportOptions Options => saved.Options;
    public DateTime Queued => saved.Queued;
    public long Bytes { get; private set; } = saved.Bytes;
    internal double WorkSeconds { get; private set; } = saved.WorkSeconds;
    internal static double EstimateWork(Mix mix, AudioExportOptions options) =>
        (options.TargetLufs.HasValue || options.Report ? 2 : 1) * AutoMix.Duration(mix.Clips);
    internal string Snapshot => saved.Snapshot;
    private ExportDemand? _demand;
    internal Mix ReadMix()
    {
        try { return Mix.FromJson(saved.Snapshot); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or NullReferenceException)
        {
            throw new IOException($"Cannot read the saved mix for {System.IO.Path.GetFileName(saved.Path)}. {ex.Message}", ex);
        }
    }
    internal ExportDemand Demand => _demand ??= ExportDemand.Of(saved, ReadMix());
    internal ExportDemand Measure(Mix mix) => _demand ??= ExportDemand.Of(saved, mix);
    internal Dictionary<string, ExportFiles.Stamp>? Outputs { get; private set; } = saved.Outputs;
    internal Dictionary<string, string>? Sources { get; private set; } = saved.Sources;
    internal Task Completion { get; set; } = Task.CompletedTask;
    internal string? Prefix { get; } = recoveryFolder is null || saved.Recovery == Guid.Empty ? null
        : System.IO.Path.Combine(recoveryFolder, saved.Recovery.ToString("N"));
    private string? _machine = saved.Machine;
    internal long ReusedFrames { get; private set; }
    internal volatile bool RecoveryLimited;
    internal void Reused(long frames) => ReusedFrames += frames;

    internal string RecoveryIdentity(string machine)
    {
        if (Prefix is null) return "";
        if (_machine is not null && _machine != machine && Outputs is { Count: > 0 })
            throw new IOException("The emulator or ROMs changed after publication started. Queue a new export.");
        if (_machine != machine)
        {
            lock (_gate) _machine = machine;
            persist();
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { Snapshot, Options, machine, Sources = Sources?.OrderBy(x => x.Key, StringComparer.Ordinal) }, Mix.Json)));
    }

    internal SavedExport Save()
    {
        lock (_gate)
            return saved with
            {
                State = _state, Active = saved.Active + _clock.Elapsed, Error = _error, Bytes = Bytes,
                Snapshot = _state == ExportState.Complete ? "" : Snapshot,
                Outputs = Outputs,
                Sources = _state == ExportState.Complete ? null : Sources,
                Machine = _machine, WorkSeconds = WorkSeconds
            };
    }

    // A resumed FLAC must come from the same SIDs as an already published WAV.
    // Reuse the identities from stem verification without reading the files again.
    internal void VerifySources(Dictionary<string, string> current)
    {
        if (Sources is { } known)
        {
            // Older range jobs also recorded SIDs beyond the cut. Only current
            // contributors need to match, including those in the limiter lookahead.
            if (current.Any(pair => known.GetValueOrDefault(pair.Key) != pair.Value))
                throw new IOException("A SID changed since the first export attempt. Restore the original or queue a new export.");
            return;
        }
        lock (_gate) Sources = current;
        persist();
    }

    internal void Ready(Dictionary<string, ExportFiles.Stamp> outputs)
    {
        lock (_gate) Outputs = outputs;
        persist();
    }

    internal void VerifyDestination(ExportFiles.Stamp? current)
    {
        // A pre-0.5.10 journal cannot establish the identity of an existing
        // target. Never replace such a file solely on size and timestamp.
        bool unchanged = saved.Original is { } original
            ? original.Digest is not null && original.Matches(current)
            : current is null;
        if (!unchanged && !(Outputs?.TryGetValue(Path, out var done) == true && done.Matches(current)))
            throw new IOException("The destination changed after you queued this mix. Export with a new filename.");
    }

    internal bool CanVerify => Outputs is { Count: > 0 } && Outputs.Values.All(s => s.Digest is not null);
    internal string? VerifyOutputHashes()
    {
        if (!CanVerify) return "No saved checksums for this export.";
        foreach (var (path, stamp) in Outputs!)
        {
            try
            {
                if (ExportFiles.Stamp.OfOutput(path)?.Digest != stamp.Digest)
                    return $"Missing or changed since export: {path}";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return $"Could not verify {path}. {e.Message}";
            }
        }
        return null;
    }

    public ExportStatus Status
    {
        get
        {
            lock (_gate)
            {
                double elapsed = _clock.Elapsed.TotalSeconds;
                TimeSpan? remaining = _fraction is > 0 and < 1 && elapsed > 0.1
                    ? TimeSpan.FromSeconds(Math.Min(1e8, elapsed * (1 - _fraction) / _fraction)) : null;
                string timings = string.Join("  ·  ", _phases.Select(phase => $"{phase.Key} {phase.Value.TotalSeconds:N1} s"));
                return new(_state, _stage, _fraction, saved.Active + _clock.Elapsed, remaining, timings, _report, _error);
            }
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_state is not (ExportState.Running or ExportState.Queued)) return;
            _run.Reset();
            _clock.Stop();
            _state = ExportState.Paused;
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_state != ExportState.Paused) return;
            _state = _started ? ExportState.Running : ExportState.Queued;
            if (_started) _clock.Start();
            _run.Set();
        }
    }

    public void Cancel(bool suspend = false)
    {
        lock (_gate)
        {
            if (_state is not (ExportState.Queued or ExportState.Running or ExportState.Paused)) return;
            _suspend = suspend;
            _stop.Cancel();
            if (!_started) _state = suspend ? ExportState.Interrupted : ExportState.Cancelled;
            _run.Set();
        }
    }

    private void Progress(string stage, double fraction)
    {
        lock (_gate)
        {
            _fraction = Math.Max(_fraction, Math.Clamp(fraction, 0, 1));
            if (stage == _stage) return;
            EndPhase();
            _stage = stage;
        }
    }

    private void EndPhase()
    {
        if (_stage != "Waiting" && _stage != "Export complete")
        {
            string key = _stage.Split(' ')[0];
            _phases[key] = _phases.GetValueOrDefault(key) + _clock.Elapsed - _phaseStart;
        }
        _phaseStart = _clock.Elapsed;
    }

    internal async Task Run(StemService stems, bool retry)
    {
        ExportState end = ExportState.Complete;
        try
        {
            lock (_gate)
            {
                _started = true;
                if (_state == ExportState.Queued)
                {
                    _state = ExportState.Running;
                    _clock.Start();
                }
            }
            var cancel = _stop.Token;
            void Wait() => _run.Wait(cancel);
            Wait();
            cancel.ThrowIfCancellationRequested();
            if (retry) stems.RetryFailed();
            Mix copy = Mix.FromJson(Snapshot);
            _report = await MixExport.Write(copy, stems, Path, Options, Progress, Wait, cancel, this).ConfigureAwait(false);
            Bytes = Outputs?.Values.Sum(stamp => stamp.Length) ?? 0;
            // A queued or paused job restored before its first render is also
            // a complete timing sample. Exclude partial work from earlier runs.
            if (saved.Active == TimeSpan.Zero && saved.Outputs is null && ReusedFrames == 0 &&
                Options.Range is null && !Options.Separate)
                WorkSeconds = EstimateWork(copy, Options);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            end = _suspend ? ExportState.Interrupted : ExportState.Cancelled;
        }
        catch (Exception e)
        {
            _error = e.GetBaseException().Message;
            end = ExportState.Failed;
        }
        finally
        {
            if (end is ExportState.Complete or ExportState.Cancelled) ExportResume.Remove(Prefix);
            lock (_gate)
            {
                _clock.Stop();
                EndPhase();
                if (end == ExportState.Complete) _stage = "Export complete";
                _state = end;
                _run.Dispose();
                _stop.Dispose();
            }
            persist();
        }
    }
}

/// <summary>One writer across all queued mixes, independent of the current timeline or project.</summary>
internal sealed partial class AudioExportQueue : IDisposable
{
    private readonly StemService _stems;
    private readonly Lock _journal = new();
    private readonly string? _path;
    private FileStream? _lease;
    private volatile string? _warning;
    private readonly List<AudioExportJob> _jobs = [];
    private Task _tail = Task.CompletedTask;
    public IReadOnlyList<AudioExportJob> Jobs => _jobs;
    public bool Active => _jobs.Any(j => j.Status.Pending);
    public bool CanRestore => _lease is not null && _warning is null;
    public string? Warning => _warning;
    private string? RecoveryFolder => _lease is null ? null : _path + ".resume";

    public AudioExportQueue(StemService stems, string? path = null)
    {
        _stems = stems;
        if (path is null) return;
        _path = Path.GetFullPath(path);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // A second instance must never restart another window's running jobs.
            _lease = File.Open(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            SavedExport[] entries;
            try
            {
                entries = JsonSerializer.Deserialize<SavedExport[]>(File.ReadAllText(_path), Mix.Json)
                    ?? throw new InvalidDataException("Invalid queue.");
            }
            catch (FileNotFoundException) { entries = []; }
            Dictionary<string, string> snapshots = [];
            foreach (var e in entries)
            {
                if (e is null || !Path.IsPathFullyQualified(e.Path) || !Enum.IsDefined(e.State)
                    || e.Active < TimeSpan.Zero || e.Active.TotalDays > 3650 || e.Bytes < 0
                    || e.Options is null || e.Options.Range is { IsValid: false } ||
                    Path.GetExtension(e.Path).ToLowerInvariant() is not (".wav" or ".flac" or ".mp3"))
                    throw new InvalidDataException("Invalid saved job.");
                var saved = ReadSnapshot(e, snapshots);
                bool open = saved.State is ExportState.Running or ExportState.Paused or ExportState.Queued;
                _jobs.Add(new(open ? saved with { State = ExportState.Interrupted } : saved, Save, RecoveryFolder));
            }
            // Only the lease owner, after successful validation of the whole
            // journal, may reclaim unreferenced private recovery files.
            _stored = entries.Select(e => e.SnapshotId).OfType<string>().Where(ValidId).ToHashSet();
            PruneSnapshots(_stored);
            ExportResume.Prune(RecoveryFolder!, entries.Where(e => e.State is not
                (ExportState.Cancelled or ExportState.Complete)).Select(e => e.Recovery).ToHashSet());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            _jobs.Clear();
            _lease?.Dispose();
            _lease = null;
            _warning = $"Queue recovery unavailable. {ex.Message}";
        }
    }

    internal int JournalWrites { get; private set; }

    private void Save()
    {
        lock (_journal)
        {
            if (_lease is null || _path is null) return;
            string temporary = _path + $".{Guid.NewGuid():N}.tmp";
            HashSet<string> next = [], valid = [];
            try
            {
                var entries = _jobs.Select(j => j.Save()).ToArray();
                var history = entries.Where(e => e.State == ExportState.Complete).TakeLast(50).ToHashSet();
                var metadata = entries.Where(e => e.State != ExportState.Complete || history.Contains(e))
                    .Select(e => Externalize(e, next, valid)).ToArray();
                using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(file, metadata, Mix.Json);
                    file.Flush(true);
                }
                File.Move(temporary, _path, overwrite: true);
                if (!_stored.IsSubsetOf(next)) PruneSnapshots(next);
                _stored = next;
                _published = valid;
                JournalWrites++;
                _warning = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                if (!next.IsSubsetOf(_stored)) PruneSnapshots(_stored);
                _warning = $"Could not save export queue. {ex.Message}";
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public async Task<AudioExportJob> EnqueueAsync(string path, string snapshot, AudioExportOptions options,
        CancellationToken token, bool paused = false)
    {
        string full = Path.GetFullPath(path);
        // Capture the file before adding the job, not when it reaches the
        // front of the queue. Only the caller's context mutates the job list.
        var original = await Task.Run(() => ExportFiles.Stamp.Read(full, hash: true, token.ThrowIfCancellationRequested), token);
        token.ThrowIfCancellationRequested();
        return Add(full, snapshot, options, original, paused);
    }

    internal AudioExportJob Enqueue(string path, string snapshot, AudioExportOptions options, bool paused = false) =>
        Add(Path.GetFullPath(path), snapshot, options, ExportFiles.Stamp.Read(path, hash: true), paused);

    private AudioExportJob Add(string full, string snapshot, AudioExportOptions options, ExportFiles.Stamp? original, bool paused)
    {
        lock (_journal)
        {
            var pending = ReservedOutputs();
            foreach (string output in ExportReview.Paths(full, options))
                if (pending.Contains(output)) throw new IOException($"{Path.GetFileName(output)} is already queued.");
            var job = NewJob(full, snapshot, options, original, paused);
            EnsureSpace([job]);
            return Start(job, false);
        }
    }

    private AudioExportJob NewJob(string full, string snapshot, AudioExportOptions options, ExportFiles.Stamp? original, bool paused)
    {
        var job = new AudioExportJob(new(full, snapshot, options, original,
            ExportState.Queued, DateTime.UtcNow, default, 0, null, null, Recovery: Guid.NewGuid()), Save, RecoveryFolder);
        if (paused) job.Pause();
        return job;
    }

    public AudioExportJob Retry(AudioExportJob failed, string? newPath = null)
    {
        if (failed.Status.State is not (ExportState.Failed or ExportState.Cancelled or ExportState.Interrupted))
            throw new InvalidOperationException("Only interrupted, failed or cancelled exports can be retried.");
        lock (_journal)
        {
            var old = failed.Save();
            if (newPath is not null)
            {
                string path = Path.GetFullPath(newPath);
                if (!Path.GetExtension(path).Equals(Path.GetExtension(old.Path), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Keep the original audio format when choosing a new filename.");
                var pending = ReservedOutputs(failed);
                foreach (string output in ExportReview.Paths(path, old.Options))
                    if (File.Exists(output) || Directory.Exists(output) || pending.Contains(output))
                        throw new IOException($"{Path.GetFileName(output)} already exists or is queued. Choose a new name.");
                // Preserve the frozen mix and all verified PCM. No previously
                // published file grants permission to replace a different path.
                old = old with { Path = path, Original = null, Outputs = null };
            }
            else
            {
                var pending = ReservedOutputs(failed);
                foreach (string output in ExportReview.Paths(old.Path, old.Options))
                    if (pending.Contains(output)) throw new IOException($"{Path.GetFileName(output)} is already queued. Use Retry as.");
            }
            var restarted = Restart(old);
            EnsureSpace([restarted]);
            if (!_jobs.Contains(failed)) throw new InvalidOperationException("This job is no longer in the queue.");
            CommitBatch([restarted], [failed]);
            return restarted;
        }
    }

    private AudioExportJob Restart(SavedExport old) => new(old with
    {
        State = ExportState.Queued, Error = null,
        Recovery = old.Recovery == Guid.Empty ? Guid.NewGuid() : old.Recovery
    }, Save, RecoveryFolder);

    internal IReadOnlyList<AudioExportJob> RestoreInterrupted(bool paused = false)
    {
        lock (_journal)
        {
            var old = _jobs.Where(j => j.Status.State == ExportState.Interrupted).ToArray();
            if (old.Length == 0) return [];
            var reserved = _jobs.Where(j => j.Status.Pending)
                .SelectMany(j => ExportReview.Paths(j.Path, j.Options)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string path in old.SelectMany(j => ExportReview.Paths(j.Path, j.Options)))
                if (!reserved.Add(path)) throw new IOException($"{Path.GetFileName(path)} is queued twice. Use Retry as.");
            var jobs = old.Select(j => Restart(j.Save())).ToArray();
            if (paused) foreach (var job in jobs) job.Pause();
            EnsureSpace(jobs);
            CommitBatch(jobs, old.ToHashSet());
            return jobs;
        }
    }

    // Call while holding the journal lock. Keep the existing list instance
    // because the queue window observes it even after a rollback.
    private void CommitBatch(AudioExportJob[] jobs, HashSet<AudioExportJob>? replacing = null)
    {
        var before = _jobs.ToArray();
        if (replacing != null) _jobs.RemoveAll(replacing.Contains);
        _jobs.AddRange(jobs);
        try
        {
            Save();
            if (_path != null && !CanRestore)
                throw new IOException(Warning ?? "Queue recovery is unavailable.");
        }
        catch
        {
            _jobs.Clear();
            _jobs.AddRange(before);
            throw;
        }
        foreach (var job in jobs) Schedule(job, replacing != null);
    }

    private AudioExportJob Start(AudioExportJob job, bool retry)
    {
        lock (_journal)
        {
            _jobs.Add(job);
            Save();
            Schedule(job, retry);
        }
        return job;
    }

    private sealed record Work(AudioExportJob Job, bool Retry, TaskCompletionSource Done);
    private readonly List<Work> _waiting = [];

    // Each slot consumes the first waiting item only when the previous slot
    // releases the renderer. A job keeps its own completion across reorders.
    private void Schedule(AudioExportJob job, bool retry)
    {
        var work = new Work(job, retry, new(TaskCreationOptions.RunContinuationsAsynchronously));
        job.Completion = work.Done.Task;
        _waiting.Add(work);
        Task previous = _tail;
        _tail = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            Work next;
            lock (_journal)
            {
                next = _waiting[0];
                _waiting.RemoveAt(0);
            }
            try
            {
                await next.Job.Run(_stems, next.Retry).ConfigureAwait(false);
                next.Done.TrySetResult();
            }
            catch (Exception ex) { next.Done.TrySetException(ex); }
        });
    }

    public void ClearFinished()
    {
        lock (_journal)
        {
            _jobs.RemoveAll(j =>
            {
                if (j.Status.Pending || j.Status.State == ExportState.Interrupted) return false;
                if (j.Status.State == ExportState.Failed) ExportResume.Remove(j.Prefix);
                return true;
            });
            Save();
        }
    }

    public void Forget(AudioExportJob job)
    {
        if (job.Status.State != ExportState.Interrupted) return;
        lock (_journal) { if (_jobs.Remove(job)) ExportResume.Remove(job.Prefix); Save(); }
    }

    public Task CancelAll(bool suspend = false)
    {
        foreach (var job in _jobs) job.Cancel(suspend);
        return _tail;
    }

    public void Dispose()
    {
        CancelAll(suspend: true).GetAwaiter().GetResult();
        lock (_journal)
        {
            _lease?.Dispose();
            _lease = null;
        }
    }
}
