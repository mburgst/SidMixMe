using System.Buffers.Binary;
using System.Text;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

/// <summary>Entries are small scalar penalties. The owning stem engine fixes
/// the sample rate, ROMs and emulator. Only verified SID bytes can hit the cache.</summary>
internal sealed class DjAuditionCache(string? folder = null, string engine = "")
{
    private static readonly ConditionalWeakTable<StemService, DjAuditionCache> Owners = new();
    internal static DjAuditionCache For(StemService owner) =>
        Owners.GetValue(owner, service => new(AppFolders.Cache, service.AuditionEngine));
    private readonly string? _file = folder == null ? null : Path.Combine(folder, Filename);
    private const string Filename = "dj-scores.bin";
    // The slot includes a digest of the engine, analysis revision, key and
    // value. Collisions, concurrent writes and torn records are cache misses.
    internal const int Revision = 1;
    private const int SlotBytes = 40; // 65,536 replaceable slots, at most 2.5 MiB
    internal static long Bytes => File.Exists(Path.Combine(AppFolders.Cache, Filename))
        ? new FileInfo(Path.Combine(AppFolders.Cache, Filename)).Length : 0;

    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            if (_file != null) File.Delete(_file);
        }
    }

    private double? Disk(string key, double? write = null)
    {
        if (_file == null) return null;
        try
        {
            if (write == null && !File.Exists(_file)) return null;
            byte[] identity = SHA256.HashData(Encoding.UTF8.GetBytes($"{Revision}:{engine}:{key}"));
            long offset = SlotBytes * BinaryPrimitives.ReadUInt16LittleEndian(identity);
            Span<byte> data = stackalloc byte[SlotBytes];
            Span<byte> signed = stackalloc byte[40];
            identity.CopyTo(signed);
            if (write is double score)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                BinaryPrimitives.WriteDoubleLittleEndian(data, score);
                data[..8].CopyTo(signed[32..]);
                SHA256.HashData(signed, data[8..]);
                using var handle = File.OpenHandle(_file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                RandomAccess.Write(handle, data, offset);
                return null;
            }
            using var input = File.OpenHandle(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (RandomAccess.Read(input, data, offset) != SlotBytes) return null;
            data[..8].CopyTo(signed[32..]);
            double value = BinaryPrimitives.ReadDoubleLittleEndian(data);
            return double.IsFinite(value) && data[8..].SequenceEqual(SHA256.HashData(signed)) ? value : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private readonly int _capacity = (int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 21, 256, 4096);
    private readonly object _gate = new();
    private readonly Dictionary<string, (double Score, long Used)> _entries = [];
    private readonly HashSet<string> _busy = [];
    private long _sequence;
    internal int Hits { get; private set; }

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
        lock (_gate)
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (_entries.TryGetValue(key, out var saved))
                {
                    _entries[key] = (saved.Score, ++_sequence);
                    Hits++;
                    return saved.Score;
                }
                if (_busy.Add(key)) break;
                // Cancellation of one plan must not poison a different plan.
                Monitor.Wait(_gate, 25);
            }
        }
        try
        {
            double? fromDisk = Disk(key);
            double score = fromDisk ?? render();
            cancel.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (fromDisk.HasValue) Hits++;
                else if (double.IsFinite(score)) Disk(key, score);
                if (_entries.Count >= _capacity)
                    _entries.Remove(_entries.MinBy(entry => entry.Value.Used).Key);
                _entries[key] = (score, ++_sequence);
            }
            return score;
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
