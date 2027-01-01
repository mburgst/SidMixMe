using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Library;

/// <summary>Local hints collected while reading SIDs. A matching entry can
/// narrow a search but never authorizes a repair without reading the SID.</summary>
internal sealed class ContentIndex(string folder)
{
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static ContentIndex? _current;
    private static readonly object Profiles = new();
    internal static ContentIndex Current
    {
        get
        {
            string root = AppFolders.Data;
            lock (Profiles)
            {
                if (_current == null || !Paths.Equals(root, _current._folder)) _current = new(root);
                return _current;
            }
        }
    }

    private readonly string _folder = folder;
    private string IndexPath => Path.Combine(_folder, "sid-content-v1.bin");
    private readonly record struct Entry(string Hash, long Ticks, int Size);
    private readonly object _gate = new(), _disk = new();
    private readonly Dictionary<string, Entry> _paths = new(Paths);
    private bool _ready;
    private long _changes, _saved;

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or ArgumentException or NotSupportedException;

    // Reading audio should never wait for the full index to load or save.
    internal void Observe(string file, string hash, int bytes)
    {
        try
        {
            if (!file.EndsWith(".sid", StringComparison.OrdinalIgnoreCase)) return;
            var info = new FileInfo(file);
            if (info.Exists && info.Length == bytes)
                Register(info.FullName, hash, info.LastWriteTimeUtc.Ticks, bytes);
        }
        catch (Exception ex) when (Recoverable(ex)) { }
    }

    internal void Register(string path, string hash, long ticks, int bytes)
    {
        var entry = new Entry(hash, ticks, bytes);
        lock (_gate)
        {
            if (_paths.TryGetValue(path, out var old) && old == entry) return;
            _paths[path] = entry;
            _changes++;
        }
    }

    private void Load()
    {
        lock (_disk)
        {
            if (_ready) return;
            try
            {
                using var reader = new BinaryReader(File.Open(IndexPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
                if (reader.ReadInt32() != 1) return;
                int count = reader.ReadInt32();
                if (count < 0 || count > 2_000_000) return;
                for (int i = 0; i < count; i++)
                {
                    string path = reader.ReadString();
                    string hash = reader.ReadString();
                    long ticks = reader.ReadInt64();
                    int bytes = reader.ReadInt32();
                    if (path.Length > 32768 || !Path.IsPathFullyQualified(path) || hash.Length != 32 || !hash.All(Uri.IsHexDigit)
                        || bytes is < 1 or > 1048576 || !path.EndsWith(".sid", StringComparison.OrdinalIgnoreCase)) continue;
                    lock (_gate) _paths.TryAdd(path, new(hash, ticks, bytes));
                }
            }
            catch (Exception ex) when (Recoverable(ex) || ex is FormatException)
            {
                // A stale or incomplete cache is safe. Unresolved searches fall back to disk.
            }
            finally { _ready = true; }
        }
    }

    internal void Flush()
    {
        lock (_disk)
        {
            lock (_gate) if (_changes == _saved) return;
            Load();
            long saved;
            KeyValuePair<string, Entry>[] snapshot;
            lock (_gate)
            {
                saved = _changes;
                snapshot = [.. _paths];
            }
            string temp = IndexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(_folder);
                using (var writer = new BinaryWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                {
                    writer.Write(1);
                    writer.Write(snapshot.Length);
                    foreach (var (file, entry) in snapshot)
                    {
                        writer.Write(file);
                        writer.Write(entry.Hash);
                        writer.Write(entry.Ticks);
                        writer.Write(entry.Size);
                    }
                }
                File.Move(temp, IndexPath, true);
                lock (_gate) _saved = saved;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                try { File.Delete(temp); }
                catch (Exception cleanup) when (Recoverable(cleanup)) { }
            }
        }
    }

    internal string? Fingerprint(string path)
    {
        Load();
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            if (Known(info) is { } hit) return hit;
            byte[] data = StemService.ReadSid(info.FullName);
            string hash = MixFile.Md5Of(data);
            Register(info.FullName, hash, info.LastWriteTimeUtc.Ticks, data.Length);
            return hash;
        }
        catch (Exception ex) when (Recoverable(ex)) { return null; }
    }

    internal string? Known(FileInfo file)
    {
        long ticks = file.LastWriteTimeUtc.Ticks, size = file.Length;
        lock (_gate)
            return _paths.TryGetValue(file.FullName, out var e) && e.Ticks == ticks && e.Size == size ? e.Hash : null;
    }

    // One in-memory pass over all roots and requests, regardless of setlist size.
    internal List<string> Candidates(ILookup<string, SourceProblem> hashes, ILookup<string, SourceProblem> names, CancellationToken token)
    {
        Load();
        List<string> matches = [];
        lock (_gate)
        {
            foreach (var (file, entry) in _paths)
            {
                token.ThrowIfCancellationRequested();
                if (hashes.Contains(entry.Hash) || names.Contains(Path.GetFileName(file))) matches.Add(file);
            }
        }
        return matches;
    }

    internal void Forget(string path)
    {
        lock (_gate)
            if (_paths.Remove(path)) _changes++;
    }
}
