using System.Diagnostics;
using System.Text.Json.Serialization;
using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Library;

internal sealed record ScanRequest(string Folder, bool AllSongs = false, int Duty = 25, bool Paused = false)
{
    [JsonIgnore] public bool Valid => !string.IsNullOrWhiteSpace(Folder) && Path.IsPathFullyQualified(Folder)
        && Duty is 10 or 25 or 50 or 100;
}

internal sealed record ScanStatus(int Done = 0, int Total = 0, int Analysed = 0, int Reused = 0, int Errors = 0,
    string File = "", double Remaining = 0, string? Message = null);

/// <summary>One optional background worker. The persistent content cache is the checkpoint,
/// so a resumed scan can safely pick up additions, removals and changed files as well.</summary>
internal sealed class LibraryScan(Func<string, byte[], int, Task<bool>> measure, CancellationToken closing) : IDisposable
{
    private CancellationTokenSource? _stop;
    private ScanRequest? _request;
    private volatile ScanStatus _status = new();
    public ScanRequest? Request => Volatile.Read(ref _request);
    public ScanStatus Status => _status;
    public volatile bool Busy;
    internal volatile bool WaitingForForeground;
    public Task Completion { get; private set; } = Task.CompletedTask;

    public void Start(ScanRequest request)
    {
        if (!request.Valid) throw new ArgumentException("Choose a folder and a valid CPU limit.");
        if (!Completion.IsCompleted) throw new InvalidOperationException("The previous scan is still stopping.");
        _stop?.Dispose();
        _stop = CancellationTokenSource.CreateLinkedTokenSource(closing);
        var token = _stop.Token;
        Volatile.Write(ref _request, request);
        _status = new();
        Completion = Task.Run(() => Run(request, token));
    }

    public void Pause(bool pause)
    {
        ScanRequest? before = Request;
        if (before is not null) Interlocked.CompareExchange(ref _request, before with { Paused = pause }, before);
    }

    public void Cancel() => _stop?.Cancel();

    private async Task Wait(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (Busy || Request is { Paused: true })
        {
            WaitingForForeground = Busy && Request is { Paused: false };
            await Task.Delay(150, token).ConfigureAwait(false);
        }
        WaitingForForeground = false;
    }

    private static bool Recoverable(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidOperationException or InvalidDataException or ArgumentException or NotSupportedException;

    private async Task Run(ScanRequest request, CancellationToken token)
    {
        try
        {
            await Wait(token);
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
            };
            var files = new List<string>();
            foreach (string path in Directory.EnumerateFiles(request.Folder, "*.sid", options))
            {
                if ((files.Count & 127) == 0) await Wait(token);
                files.Add(path);
            }
            int done = 0, read = 0, cached = 0, errors = 0;
            double seconds = 0, debt = 0;
            // Throttle wall time of one active worker. Coalesce delays for cache hits.
            async Task Rest(long start)
            {
                double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
                seconds += elapsed * 100 / request.Duty;
                debt += elapsed * (100.0 / request.Duty - 1);
                if (debt >= 0.02)
                {
                    await Task.Delay(TimeSpan.FromSeconds(debt), token).ConfigureAwait(false);
                    debt = 0;
                }
            }

            foreach (string path in files)
            {
                await Wait(token);
                _status = _status with { Total = files.Count, File = Path.GetFileName(path) };
                long start = Stopwatch.GetTimestamp();
                byte[] data;
                SidFile sid;
                try
                {
                    data = StemService.ReadSid(path);
                    sid = SidFile.Parse(data);
                }
                catch (Exception e) when (Recoverable(e))
                {
                    errors++;
                    await Rest(start);
                    Report();
                    continue;
                }

                for (int i = 1; i <= (request.AllSongs ? sid.Songs : 1); i++)
                {
                    if (i > 1)
                    {
                        await Wait(token);
                        start = Stopwatch.GetTimestamp();
                    }
                    try
                    {
                        if (await measure(path, data, request.AllSongs ? i : sid.StartSong).ConfigureAwait(false))
                            cached++;
                        else read++;
                    }
                    catch (Exception e) when (Recoverable(e)) { errors++; }
                    await Rest(start);
                }
                Report();
            }

            void Report()
            {
                done++;
                _status = new(done, files.Count, read, cached, errors, _status.File, seconds / done * (files.Count - done));
            }

            _status = _status with { Message = files.Count == 0 ? "No SID files found." : "Scan complete." };
        }
        catch (OperationCanceledException) { _status = _status with { Message = "Scan stopped. Completed results are kept." }; }
        catch (Exception e) { _status = _status with { Message = $"Scan stopped. {e.Message}" }; }
        finally
        {
            WaitingForForeground = false;
            Volatile.Write(ref _request, null);
        }
    }

    public void Dispose()
    {
        Cancel();
        _stop?.Dispose();
    }
}
