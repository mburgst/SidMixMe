using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <param name="Sound">What can be played now; null until the first rendering starts, and growing while it runs.</param>
/// <param name="IsExact">Sound has the clip's tempo, loops and pitch already in it, and runs in heard time.</param>
/// <param name="IsFinal">Nothing better is on its way.</param>
public sealed record ClipSound(StemSet? Sound, bool IsExact, bool IsFinal, double Progress, string? Error);

/// <summary>
/// Renders what the clips need, in the background, and keeps it in files. A clip that
/// keeps its pitch at another tempo is rendered for exactly that tempo; until that is
/// done the player stretches the original.
/// </summary>
public sealed class StemService(C64Roms roms, int sampleRate) : IDisposable
{
    private const int FormatVersion = 2;

    private sealed class Job
    {
        public volatile StemSet? Result;
        public volatile StemSet? Live;
        public double Progress;
        public volatile string? Error;
        public required CancellationTokenSource Cancel;
        public Task Task = Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<string, Job> _jobs = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<SidRecording>>> _recordings = new();
    private readonly SemaphoreSlim _turns = new(2);
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();

    /// <summary>Raised on a background thread when a rendering is done or has failed.</summary>
    public event Action? Changed;

    public static byte[] ReadSid(string path)
    {
        var info = new FileInfo(path);
        return info.Length <= 1 << 20 ? File.ReadAllBytes(path) : throw new InvalidDataException("The file is too large for a SID tune.");
    }

    /// <summary>What there is, without starting another tempo or pitch: for while one is still being dragged.</summary>
    public ClipSound Peek(Clip clip)
    {
        bool arranged = clip.KeepPitch && clip.ChangesTempo;
        string key = arranged ? ArrangedKey(clip) : OriginalKey(clip, clip.Semitones);
        if (_jobs.TryGetValue(key, out Job? job) && job.Result is { } done)
            return new ClipSound(done, arranged, true, 1, null);
        return Describe(Start(OriginalKey(clip, 0), clip, 0, arranged: false), null, false) with { IsFinal = false };
    }

    public ClipSound Get(Clip clip)
    {
        Job original = Start(OriginalKey(clip, 0), clip, 0, arranged: false);
        bool arranged = clip.KeepPitch && clip.ChangesTempo;
        if (!arranged && clip.Semitones == 0)
            return Describe(original, null, false);
        string key = arranged ? ArrangedKey(clip) : OriginalKey(clip, clip.Semitones);
        // The original goes first: it is what can be heard at once.
        return Describe(original, original.Result is null ? null : Start(key, clip, clip.Semitones, arranged), arranged);
    }

    private static ClipSound Describe(Job original, Job? better, bool arranged)
    {
        if (better?.Result is { } done)
            return new ClipSound(done, arranged, true, 1, null);
        bool final = better is null && original.Result is not null || better?.Error is not null || original.Error is not null;
        return new ClipSound(original.Result ?? original.Live, false, final, (better ?? original).Progress, better?.Error ?? original.Error);
    }

    /// <summary>Stops renderings that no clip asks for any more.</summary>
    public void Keep(IEnumerable<Clip> clips)
    {
        HashSet<string> wanted = [];
        foreach (Clip clip in clips)
        {
            wanted.Add(OriginalKey(clip, 0));
            wanted.Add(OriginalKey(clip, clip.Semitones));
            wanted.Add(ArrangedKey(clip));
        }
        lock (_gate)
        {
            foreach ((string key, Job job) in _jobs)
            {
                if (!wanted.Contains(key) && job.Result is null && _jobs.TryRemove(key, out _))
                    job.Cancel.Cancel();
            }
        }
    }

    /// <summary>Waits until every clip has its final sound.</summary>
    public async Task Finish(IReadOnlyList<Clip> clips, Action<double>? progress, CancellationToken cancel)
    {
        while (true)
        {
            ClipSound[] sounds = [.. clips.Select(Get)];
            if (sounds.FirstOrDefault(s => s.Error is not null) is { } failed)
                throw new InvalidDataException(failed.Error);
            if (sounds.All(s => s.IsFinal))
                return;
            progress?.Invoke(sounds.Average(s => s.IsFinal ? 1 : s.Progress));
            await Task.Delay(100, cancel);
        }
    }

    public Task<SidRecording> Record(string file, int song, double length)
    {
        string key = $"{Fingerprint(file)}-{song}-{Text(length)}";
        // Failures are not kept: the file may be back the next time.
        Lazy<Task<SidRecording>> entry = _recordings.GetOrAdd(key, _ => new(() =>
            Task.Run(() => SidRecording.Record(ReadSid(file), song, length, roms, _closing.Token))));
        _ = entry.Value.ContinueWith(t => _recordings.TryRemove(key, out _), TaskContinuationOptions.NotOnRanToCompletion);
        return entry.Value;
    }

    private Job Start(string key, Clip clip, double semitones, bool arranged)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(key, out Job? known))
                return known;
            var job = new Job { Cancel = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token) };
            _jobs[key] = job;
            Clip copy = clip.Copy();
            job.Task = Task.Run(() => Run(job, key, copy, semitones, arranged));
            return job;
        }
    }

    private async Task Run(Job job, string key, Clip clip, double semitones, bool arranged)
    {
        CancellationToken cancel = job.Cancel.Token;
        try
        {
            string path = Path.Combine(AppFolders.Cache, key + ".stems");
            if (StemSet.TryOpen(path) is { } cached)
            {
                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (IOException) { }
                job.Result = cached;
                return;
            }

            await _turns.WaitAsync(cancel);
            try
            {
                SidRecording recording = await Record(clip.File, clip.Song, clip.Length);
                Func<SidRecording, int?, SidRecording>? arrange = null;
                if (arranged)
                {
                    var time = new TimeMap(clip.Speed, clip.Tempo);
                    arrange = (source, track) => SidArranger.Apply(source,
                        Arrangement.Of(clip, track is int t ? clip.Tracks[t].Loop : null), time, semitones);
                }
                else if (semitones != 0)
                    arrange = (source, _) => SidArranger.Apply(source, [new Piece(0, clip.Length, 0)], new TimeMap(1, new Curve()), semitones);

                StemData data = SidStems.Render(recording, sampleRate, arrange,
                    arranged ? track => clip.Tracks[track].Loop is not null : null, done => job.Progress = done, cancel,
                    live =>
                    {
                        job.Live = new StemSet(live);
                        Changed?.Invoke();
                    });
                cancel.ThrowIfCancellationRequested();
                job.Result = StemSet.Save(path, data);
                job.Live = null;
            }
            finally
            {
                _turns.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _jobs.TryRemove(new KeyValuePair<string, Job>(key, job));
        }
        catch (Exception e)
        {
            job.Error = e.Message;
        }
        finally
        {
            if (!_closing.IsCancellationRequested)
                Changed?.Invoke();
        }
    }

    // ---- names of the cache files --------------------------------------------

    private readonly ConcurrentDictionary<string, string> _fingerprints = new();

    private string Fingerprint(string file) => _fingerprints.GetOrAdd(file, path =>
    {
        try { return Convert.ToHexString(MD5.HashData(ReadSid(path))).ToLowerInvariant(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return "missing"; }
    });

    private static string Text(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private string OriginalKey(Clip clip, double semitones) =>
        $"{Fingerprint(clip.File)}-{clip.Song}-{Text(clip.Length)}-{Text(semitones)}-{sampleRate}-v{FormatVersion}";

    private string ArrangedKey(Clip clip)
    {
        string shape = JsonSerializer.Serialize(new
        {
            clip.Speed, clip.Tempo.Points, clip.Loop, Loops = clip.Tracks.Select(t => t.Loop), End = Math.Max(clip.ArrangedLength, clip.Out)
        });
        return OriginalKey(clip, clip.Semitones) + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(shape)))[..24].ToLowerInvariant();
    }

    /// <summary>Deletes the files not used for longest until the rest fits. Call before anything is opened.</summary>
    public static void Prune(long maxBytes)
    {
        try
        {
            if (!Directory.Exists(AppFolders.Cache))
                return;
            long sum = 0;
            foreach (FileInfo file in new DirectoryInfo(AppFolders.Cache).GetFiles("*.stems").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                sum += file.Length;
                if (sum > maxBytes)
                    file.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another copy of the program is using them. Next time.
        }
    }

    public void Dispose()
    {
        _closing.Cancel();
        // The native code must be out of its buffers before the process goes on.
        try { Task.WaitAll([.. _jobs.Values.Select(j => j.Task)], 5000); } catch (AggregateException) { }
    }
}
