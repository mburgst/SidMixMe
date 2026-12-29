using System.Diagnostics;
using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal enum ExportState { Queued, Running, Paused, Complete, Cancelled, Failed }

internal sealed record ExportStatus(ExportState State, string Stage, double Fraction, TimeSpan Active, TimeSpan? Remaining,
    string Timings, MasterReport? Report, string? Error)
{
    internal bool Pending => State is ExportState.Running or ExportState.Paused or ExportState.Queued;
}

/// <summary>One snapshot of the editor. Pause and resume preserve encoder state and partial files.</summary>
internal sealed class AudioExportJob(string path, string snapshot, AudioExportOptions options, ExportFiles.Stamp? destination)
{
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _run = new(true);
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _clock = new();
    private readonly Dictionary<string, TimeSpan> _phases = [];
    private ExportState _state = ExportState.Queued;
    private double _fraction;
    private string _stage = "Waiting";
    private TimeSpan _phaseStart;
    private MasterReport? _report;
    private string? _error;
    private bool _started;

    public string Path => path;
    public AudioExportOptions Options => options;
    internal string Snapshot => snapshot;
    internal ExportFiles.Stamp? Original => destination;
    internal Task Completion { get; set; } = Task.CompletedTask;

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
                return new(_state, _stage, _fraction, _clock.Elapsed, remaining, timings, _report, _error);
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

    public void Cancel()
    {
        lock (_gate)
        {
            if (_state is not (ExportState.Queued or ExportState.Running or ExportState.Paused)) return;
            _stop.Cancel();
            if (!_started) _state = ExportState.Cancelled;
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
            if (ExportFiles.Stamp.Read(path) != destination)
                throw new IOException("The destination changed after you queued this mix. Export with a new filename.");
            if (retry) stems.RetryFailed();
            Mix copy = Mix.FromJson(snapshot);
            _report = await MixExport.Write(copy, stems, path, options, Progress, Wait, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            end = ExportState.Cancelled;
        }
        catch (Exception e)
        {
            _error = e.GetBaseException().Message;
            end = ExportState.Failed;
        }
        finally
        {
            lock (_gate)
            {
                _clock.Stop();
                EndPhase();
                _state = end;
                _run.Dispose();
                _stop.Dispose();
            }
        }
    }
}

/// <summary>One writer across all queued mixes, independent of the current timeline or project.</summary>
internal sealed class AudioExportQueue(StemService stems)
{
    // Commands are serialised by the window. Only status and progress cross threads.
    private readonly List<AudioExportJob> _jobs = [];
    private Task _tail = Task.CompletedTask;
    public IReadOnlyList<AudioExportJob> Jobs => _jobs;
    public bool Active => _jobs.Any(j => j.Status.Pending);

    public AudioExportJob Enqueue(string path, string snapshot, AudioExportOptions options, bool paused = false)
    {
        var job = new AudioExportJob(Path.GetFullPath(path), snapshot, options, ExportFiles.Stamp.Read(path));
        if (paused) job.Pause();
        return Start(job, false);
    }

    public AudioExportJob Retry(AudioExportJob failed)
    {
        if (failed.Status.State is not (ExportState.Failed or ExportState.Cancelled))
            throw new InvalidOperationException("Only a failed or cancelled export can be retried.");
        _jobs.Remove(failed);
        return Start(new(failed.Path, failed.Snapshot, failed.Options, failed.Original), true);
    }

    private AudioExportJob Start(AudioExportJob job, bool retry)
    {
        Task previous = _tail;
        _jobs.Add(job);
        job.Completion = _tail = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            await job.Run(stems, retry).ConfigureAwait(false);
        });
        return job;
    }

    public void ClearFinished() => _jobs.RemoveAll(j => !j.Status.Pending);

    public Task CancelAll()
    {
        foreach (var job in _jobs) job.Cancel();
        return _tail;
    }
}
