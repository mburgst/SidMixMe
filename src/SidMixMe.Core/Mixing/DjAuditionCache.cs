using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Audio;

namespace SidMixMe.Mixing;

/// <summary>Entries are small scalar penalties. The owning stem engine fixes
/// the sample rate, ROMs and emulator. Only verified SID bytes can hit the cache.</summary>
internal sealed class DjAuditionCache
{
    private static readonly ConditionalWeakTable<StemService, DjAuditionCache> Owners = new();
    internal static DjAuditionCache For(StemService owner) => Owners.GetValue(owner, _ => new());

    private readonly int _capacity = (int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 21, 256, 4096);
    private readonly object _gate = new();
    private readonly Dictionary<string, (double Score, long Used)> _entries = [];
    private readonly HashSet<string> _busy = [];
    private long _sequence;
    internal int Hits { get; private set; }

    internal static string Key(Clip old, Clip next, string leftId, string rightId, double swap, int bars)
    {
        static Clip Source(Clip original, string hash)
        {
            // Generated clip IDs, local paths and cosmetic fields change
            // between planning runs. Retain all curves and exact timing.
            var c = original.Copy();
            c.Id = hash;
            c.File = c.Title = c.Author = "";
            c.SourceId = null;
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
            double score = render();
            cancel.ThrowIfCancellationRequested();
            lock (_gate)
            {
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
