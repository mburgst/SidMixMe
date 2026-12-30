using System.Collections.Concurrent;
using System.Text.Json;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Library;

/// <summary>One result per SID content, song, duration and chip setup. Browser scans
/// share the grid with detailed measurements, even when both are requested together.</summary>
internal sealed class AnalysisCache
{
    // Bump for changes to the grid, rendering, meter or interpretation of any value.
    internal const int Version = 3;
    internal sealed record Key(string Content, int Song, double Length, bool Full, ChipSound? Sound);
    private sealed record Row(string File, Key Id, TuneAnalysis Result);
    private readonly string _path = Path.Combine(AppFolders.Data, $"analysis-{Version}.jsonl");
    private readonly ConcurrentDictionary<Key, Task<TuneAnalysis>> _results = new();
    private readonly Lock _write = new();
    internal Task<HashSet<(string File, int Song)>> Loaded { get; }

    internal AnalysisCache() => Loaded = Task.Run(Load);

    public async Task<TuneAnalysis> Find(string file, Key id, Func<Task<TuneAnalysis>> analyse)
    {
        await Loaded.ConfigureAwait(false);
        if (_results.TryGetValue(id, out var saved))
            return await saved.ConfigureAwait(false);

        var ready = new TaskCompletionSource<TuneAnalysis>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<TuneAnalysis> shared = _results.GetOrAdd(id, ready.Task);
        if (shared == ready.Task)
        {
            try
            {
                var result = (await analyse().ConfigureAwait(false)) with { ContentId = id.Content };
                Write(new(file, id, result));
                ready.SetResult(result);
            }
            catch (Exception e)
            {
                _results.TryRemove(id, out _);
                ready.SetException(e);
            }
        }
        return await shared.ConfigureAwait(false);
    }

    internal bool Contains(Key key) => _results.ContainsKey(key);

    internal TuneAnalysis? Peek(Key key) =>
        _results.TryGetValue(key, out var saved) && saved.IsCompletedSuccessfully ? saved.Result : null;

    private static bool Valid(Row? row) =>
        row is { File.Length: > 0, Id: { Content.Length: 32, Song: > 0, Length: > 0, Sound: not { IsValid: false } }, Result: { } t }
        && row.Id.Content == t.ContentId && t.Bpm is null or >= Beats.MinBpm and <= Beats.MaxBpm
        && t.Key is null or { Length: <= 3 } && t.Tuning is >= -0.5 and <= 0.5
        && t.Confidence is >= 0 and <= 1 && t.Peak is >= 0 and <= 2 && t.Loudness is null or >= -70 and <= 20
        && t.Entry >= 0 && t.Entry <= t.Exit && t.Exit <= t.MusicEnd && t.MusicEnd <= row.Id.Length + 0.1
        // Keep the browser index. Detailed analysis validates its section
        // activity data and refreshes older rows on demand.
        && (!row.Id.Full || t.MusicEnd > 0 && t.Sections?.Valid(row.Id.Length) == true);

    private HashSet<(string File, int Song)> Load()
    {
        HashSet<(string File, int Song)> files = [];
        try
        {
            if (File.Exists(_path))
                foreach (string line in File.ReadLines(_path))
                {
                    Row? row;
                    try { row = JsonSerializer.Deserialize<Row>(line); }
                    catch (JsonException) { continue; } // A single truncated line is harmless.
                    if (row is null || !Valid(row)) continue;
                    _results[row.Id] = Task.FromResult(row.Result);
                    files.Add((row.File, row.Id.Song));
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return files;
    }

    private void Write(Row row)
    {
        try
        {
            lock (_write)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.AppendAllText(_path, JsonSerializer.Serialize(row) + "\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
