using System.Collections.Concurrent;
using System.Globalization;
using SidMixMe.Sid;

namespace SidMixMe.Library;

public sealed record TuneFact(double? Bpm, string? Key);

/// <summary>
/// Tempo and key of tunes that are only looked at in the browser. One quiet thread finds
/// them, in the order of the list, and a file remembers them.
/// </summary>
public sealed class TuneFacts : IDisposable
{
    private const string FileName = "tempo-and-key-1.tsv";

    private readonly Func<string, TuneFact> _find;
    private readonly ConcurrentDictionary<string, TuneFact> _known = new();
    private readonly ConcurrentDictionary<string, string> _keys = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile IReadOnlyList<string> _wanted = [];
    private volatile bool _closing;

    /// <summary>Raised on the background thread for each tune that has become known.</summary>
    public event Action<string>? Found;

    /// <param name="find">Does the work for a file; may throw.</param>
    public TuneFacts(Func<string, TuneFact> find)
    {
        _find = find;
        _thread = new Thread(Run) { IsBackground = true, Name = "SidMixMe tempo and key", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    private static string FilePath => Path.Combine(AppFolders.Data, FileName);

    /// <summary>The list to work on now, instead of the one before.</summary>
    public void Want(IReadOnlyList<string> files)
    {
        _wanted = files;
        _wake.Set();
    }

    /// <summary>Null while it is not known.</summary>
    public TuneFact? Get(string file) => _keys.TryGetValue(file, out string? key) && _known.TryGetValue(key, out TuneFact? fact) ? fact : null;

    private void Run()
    {
        Load();
        while (!_closing)
        {
            IReadOnlyList<string> wanted = _wanted;
            // First those a file already knows, all at once; then the work.
            foreach (string file in wanted)
            {
                if (_closing || wanted != _wanted) break;
                if (!_keys.ContainsKey(file) && Key(file) is { } key)
                {
                    _keys[file] = key;
                    if (_known.ContainsKey(key)) Found?.Invoke(file);
                }
            }
            foreach (string file in wanted)
            {
                if (_closing || wanted != _wanted) break;
                if (!_keys.TryGetValue(file, out string? key) || _known.ContainsKey(key))
                    continue;
                TuneFact fact;
                try { fact = _find(file); }
                catch (OperationCanceledException) { break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { fact = new TuneFact(null, null); }
                _known[key] = fact;
                Save(key, fact);
                Found?.Invoke(file);
            }
            if (!_closing && wanted == _wanted)
                _wake.WaitOne();
        }
    }

    /// <summary>A changed file is another tune.</summary>
    private static string? Key(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && !file.Contains('\t') ? $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return;
            foreach (string line in File.ReadLines(FilePath))
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 3)
                    _known[parts[0]] = new TuneFact(double.TryParse(parts[1], CultureInfo.InvariantCulture, out double bpm)
                        && bpm is >= Mixing.Beats.MinBpm and <= Mixing.Beats.MaxBpm ? bpm : null, parts[2].Length > 0 ? parts[2] : null);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Save(string key, TuneFact fact)
    {
        try
        {
            Directory.CreateDirectory(AppFolders.Data);
            File.AppendAllText(FilePath, $"{key}\t{fact.Bpm?.ToString("F3", CultureInfo.InvariantCulture)}\t{fact.Key}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Found again the next time.
        }
    }

    public void Dispose()
    {
        _closing = true;
        _wake.Set();
        _thread.Join(3000);
    }
}
