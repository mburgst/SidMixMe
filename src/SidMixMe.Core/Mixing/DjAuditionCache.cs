using System.Buffers.Binary;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using System.Text;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Entries are small scalar penalties. The owning stem engine fixes
/// the sample rate, ROMs and emulator. Only verified SID bytes can hit the cache.</summary>
internal sealed class DjAuditionCache(string? folder = null, string engine = "") : IDisposable
{
    private static readonly ConditionalWeakTable<StemService, DjAuditionCache> Owners = new();
    internal static DjAuditionCache For(StemService owner) =>
        Owners.GetValue(owner, service => new(AppFolders.Cache, service.AuditionEngine));
    private readonly string? _file = folder == null ? null : Path.Combine(folder, Filename);
    private const string Filename = "dj-scores.bin";
    // The slot includes a digest of the engine, analysis revision, key and
    // value. Collisions, concurrent writes and torn records are cache misses.
    internal const int Revision = 3;
    private const int SlotBytes = 48; // 65,536 scores with original render duration, bounded to 3 MiB
    internal static long Bytes => File.Exists(Path.Combine(AppFolders.Cache, Filename))
        ? new FileInfo(Path.Combine(AppFolders.Cache, Filename)).Length : 0;

    internal static void Close(StemService owner)
    {
        if (Owners.TryGetValue(owner, out var cache)) cache.Dispose();
    }

    private readonly record struct Result(double Score, double Milliseconds);
    private readonly record struct Entry(string Key, Result Value);
    private readonly int _capacity = (int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 21, 256, 4096);
    private readonly object _gate = new(), _storage = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _recent = [];
    private readonly HashSet<string> _busy = [];
    private SafeFileHandle? _handle;
    private int _generation, _misses;
    private bool _disposed;
    private double _saved;
    internal int Hits { get; private set; }
    internal int Opens { get; private set; }
    internal int Count { get { lock (_gate) return _entries.Count; } }

    internal string Statistics
    {
        get
        {
            lock (_gate)
                return Hits + _misses == 0 ? "No trials yet" :
                    $"{Hits}/{Hits + _misses} hits ({100d * Hits / (Hits + _misses):0}%) · ≈{_saved / 1000:0.0} s saved";
        }
    }

    internal void Clear() => Reset(false);
    public void Dispose() => Reset(true);

    private void Reset(bool closing)
    {
        // No file operation holds the score lock. A render still running
        // during Clear must not repopulate either cache with its old result.
        lock (_storage)
        {
            lock (_gate)
            {
                _disposed |= closing;
                _generation++;
                _entries.Clear();
                _recent.Clear();
                Hits = _misses = 0;
                _saved = 0;
            }
            _handle?.Dispose();
            _handle = null;
            if (!closing && _file != null) File.Delete(_file);
        }
    }

    private Result? Disk(int generation, string key, Result? write = null)
    {
        if (_file == null) return null;
        byte[] identity = SHA256.HashData(Encoding.UTF8.GetBytes($"{Revision}:{engine}:{key}"));
        long offset = SlotBytes * BinaryPrimitives.ReadUInt16LittleEndian(identity);
        Span<byte> data = stackalloc byte[SlotBytes];
        Span<byte> signed = stackalloc byte[48];
        identity.CopyTo(signed);
        lock (_storage)
        {
            if (_disposed || generation != _generation) return null;
            try
            {
                if (_handle == null)
                {
                    if (write == null && !File.Exists(_file)) return null;
                    Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                    _handle = File.OpenHandle(_file, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
                    Opens++;
                }
                if (write is Result value)
                {
                    BinaryPrimitives.WriteDoubleLittleEndian(data, value.Score);
                    BinaryPrimitives.WriteDoubleLittleEndian(data[8..], value.Milliseconds);
                    data[..16].CopyTo(signed[32..]);
                    SHA256.HashData(signed, data[16..]);
                    RandomAccess.Write(_handle, data, offset);
                    return null;
                }
                if (RandomAccess.Read(_handle, data, offset) != SlotBytes) return null;
                data[..16].CopyTo(signed[32..]);
                if (!data[16..].SequenceEqual(SHA256.HashData(signed))) return null;
                var score = BinaryPrimitives.ReadDoubleLittleEndian(data);
                var elapsed = BinaryPrimitives.ReadDoubleLittleEndian(data[8..]);
                return double.IsFinite(score) && double.IsFinite(elapsed) && elapsed >= 0 ? new(score, elapsed) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _handle?.Dispose();
                _handle = null;
                return null;
            }
        }
    }

    internal static string Key(Clip old, Clip next, string leftId, string rightId, double swap, int bars)
    {
        // Preserve the relative delay and fractional audio frame. Remove
        // floating point jitter from adding a whole-frame timeline offset.
        const int rate = LoudnessMeter.Rate;
        var origin = Math.Floor(Math.Round(old.Start * rate, 6));
        Clip Source(Clip original, string hash)
        {
            // Generated clip IDs, local paths and cosmetic fields change
            // between planning runs. Retain all curves and exact timing.
            var c = original.Copy();
            c.Id = hash;
            c.File = c.Title = c.Author = "";
            c.SourceId = null;
            c.Start = Math.Round(original.Start * rate - origin, 6);
            // JSON keeps the sign of a negative zero. A whole-frame
            // translation can otherwise miss just below a frame boundary.
            if (c.Start == 0) c.Start = 0d;
            c.BuiltStamp = null;
            c.BuiltStart = null;
            c.Colour = null;
            c.Lane = 0;
            c.Locked = c.LockTransition = c.Pinned = false;
            return c;
        }
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            A = Source(old, leftId), B = Source(next, rightId), swap, bars
        });
        return Convert.ToHexString(SHA256.HashData(data));
    }

    internal double Measure(string key, Func<double> render, CancellationToken cancel)
    {
        int generation;
        lock (_gate)
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (_entries.TryGetValue(key, out var saved))
                {
                    _recent.Remove(saved);
                    _recent.AddFirst(saved);
                    Hits++;
                    _saved += saved.Value.Value.Milliseconds;
                    return saved.Value.Value.Score;
                }
                if (_busy.Add(key)) break;
                Monitor.Wait(_gate, 25);
            }
            generation = _generation;
        }
        try
        {
            var disk = Disk(generation, key);
            cancel.ThrowIfCancellationRequested();
            long start = Stopwatch.GetTimestamp();
            var value = disk ?? new Result(render(), Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            cancel.ThrowIfCancellationRequested();
            if (!double.IsFinite(value.Score)) return value.Score;
            if (!disk.HasValue) Disk(generation, key, value);
            lock (_gate)
            {
                if (!_disposed && generation == _generation)
                {
                    if (disk.HasValue) { Hits++; _saved += value.Milliseconds; }
                    else _misses++;
                    if (_entries.Count >= _capacity)
                    {
                        _entries.Remove(_recent.Last!.Value.Key);
                        _recent.RemoveLast();
                    }
                    _entries[key] = _recent.AddFirst(new Entry(key, value));
                }
            }
            return value.Score;
        }
        finally
        {
            lock (_gate)
            {
                _busy.Remove(key);
                Monitor.PulseAll(_gate);
            }
        }
    }
}
