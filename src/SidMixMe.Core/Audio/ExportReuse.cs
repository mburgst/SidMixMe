using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Levels and mixer state depend on rendered sound, not on editor metadata.
/// On a restart both caches are tied to the same runtime, SID engine and ROM set.</summary>
internal sealed class ExportReuse
{
    private static readonly ConditionalWeakTable<StemService, History> Histories = new();
    internal static (int Levels, int Points) Count(StemService stems)
    {
        if (!Histories.TryGetValue(stems, out var history)) return default;
        lock (history.Gate) return (history.Levels.Count, history.Points.Count);
    }

    internal static void Clear(StemService stems, bool levels)
    {
        if (levels) MasterReportCache.Clear();
        else MixerPointCache.Clear();
        if (!Histories.TryGetValue(stems, out var history)) return;
        lock (history.Gate)
        {
            if (levels) history.Levels.Clear();
            else history.Points.Clear();
        }
    }
    private sealed class History
    {
        internal readonly Lock Gate = new();
        internal readonly List<(long At, string Key, byte[] State)> Points = [];
        internal readonly List<(ExportWindow Window, string Key, MasterReport Report)> Levels = [];
    }

    private readonly History _history;
    private readonly (long First, string Key)[] _prefixes;
    private readonly string _empty;
    private readonly string _machine;
    private readonly string[] _ids;
    private readonly Dictionary<string, int> _ordinals = new(StringComparer.Ordinal);

    public ExportReuse(StemService stems, MixPlan plan, IReadOnlyDictionary<string, string> verified)
    {
        _history = Histories.GetValue(stems, static _ => new History());
        _machine = stems.MachineId;
        _ids = [.. plan.Clips.Select(p => p.Clip.Id)];
        for (int j = 0; j < _ids.Length; j++) _ordinals.TryAdd(_ids[j], j);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(BitConverter.GetBytes(plan.Gain));
        _empty = Convert.ToHexString(hash.GetCurrentHash());
        _prefixes = new (long, string)[plan.Clips.Length];
        // At time t, include every contribution that could have entered the limiter.
        // Keep the summation order in the key even when clips were stored out of order.
        int i = 0;
        foreach (var (ordinal, slot) in plan.Clips.Index().OrderBy(p => p.Item.Clip.Start))
        {
            var c = slot.Clip;
            // Only keep effective playback inputs. The SID digest identifies the song
            // across renames. Clip IDs route state by ordinal, including repeated tunes.
            var input = new
            {
                ordinal, route = _ordinals[c.Id], source = verified[c.File], c.Song, c.Length, c.Start, c.In, c.Out,
                sound = c.Sound?.Reduced, slot.IsExact, slot.Stretch, slot.Sound.Seconds, slot.Sound.Frames,
                slot.Sound.HasSamples, c.Speed, tempo = PlaybackShape.Points(c.Tempo), c.Semitones, c.Loop,
                slot.Level, c.Gain, volume = PlaybackShape.Points(c.Volume),
                bass = Eq(c.Bass), mid = Eq(c.Mid), treble = Eq(c.Treble),
                c.Filter, filterCurve = PlaybackShape.Points(c.FilterCurve), slot.EchoFrom, slot.EchoDelay,
                enter = Voice(c.FadeIn), leave = Voice(c.FadeOut), roles = c.RoleMap?.Audible,
                tracks = slot.Tracks.Select(t => new
                {
                    t.Audible, t.Settings.Gain, volume = PlaybackShape.Points(t.Settings.Volume),
                    loop = PlaybackShape.Loop(t.Settings.Loop)
                })
            };
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(input));
            long first = (long)Math.Ceiling(c.Start * Player.SampleRate);
            _prefixes[i++] = (first, Convert.ToHexString(hash.GetCurrentHash()));
        }

        static object Eq(Band band) => new { band.Gain, curve = PlaybackShape.Points(band.Curve) };
        static object? Voice(BlendMark? fade) => fade?.Voice == null ? null : new { fade.From, fade.To, fade.Voice };
    }

    private string Prefix(long frame)
    {
        int i = _prefixes.Length;
        while (i > 0 && _prefixes[i - 1].First >= frame + Limiter.Delay) i--;
        return i > 0 ? _prefixes[i - 1].Key : _empty;
    }

    private string PointKey(long frame) => MasterReportCache.Key(_machine, "mixer/" + Prefix(frame), new(frame, frame));

    internal long Resume(long start, ref MixRenderer renderer)
    {
        if (start < ExportWindow.Block) return 0;
        long best = 0;
        byte[]? candidate = null;
        lock (_history.Gate)
        {
            foreach (var point in _history.Points)
                if (point.At <= start && point.At > best && point.Key == PointKey(point.At))
                    (best, candidate) = (point.At, point.State);
        }
        if (start - best >= ExportWindow.Block)
        {
            var disk = MixerPointCache.Latest(best, start, PointKey, _ids);
            if (disk.State != null)
            {
                renderer = disk.State;
                return disk.Frame;
            }
        }
        if (candidate == null || MixerPointCache.Decode(candidate, PointKey(best), best, _ids) is not { } state) return 0;
        renderer = state;
        return best;
    }

    // Save at coarse intervals and at the exact block containing a requested cut.
    internal void Remember(long at, long start, MixRenderer renderer)
    {
        if (at == 0 || (at % (256 * ExportWindow.Block) != 0 && at != start / ExportWindow.Block * ExportWindow.Block)) return;
        string key = PointKey(at);
        byte[] data;
        lock (_history.Gate)
        {
            if (_history.Points.Any(p => p.At == at && p.Key == key)) return;
            if (MixerPointCache.Encode(renderer, key, _ordinals) is not { } encoded) return;
            data = encoded;
            if (_history.Points.Count >= 96) _history.Points.RemoveAt(0);
            _history.Points.Add((at, key, data));
        }
        MixerPointCache.Store(key, at, data);
    }

    internal MasterReport Measure(MixPlan plan, MixRange? range, Action<double> progress, CancellationToken cancel,
        bool checkpoints = true)
    {
        cancel.ThrowIfCancellationRequested();
        var window = ExportWindow.Of(plan.Length, range);
        long end = window.RenderEnd(plan.Length);
        string key = Prefix(end) + "/" + end;
        MasterReport? found = null;
        lock (_history.Gate)
        {
            foreach (var item in _history.Levels)
                if (item.Window == window && item.Key == key) { found = item.Report; break; }
        }
        if (found is not null) { progress(1); return found; }
        string identity = MasterReportCache.Key(_machine, key, window);
        var measured = MasterReportCache.Read(identity);
        if (measured is null)
        {
            measured = MasterCheck.Measure(plan, progress, cancel, range, checkpoints ? this : null);
            cancel.ThrowIfCancellationRequested();
            MasterReportCache.Store(identity, measured);
        }
        else progress(1);
        cancel.ThrowIfCancellationRequested();
        lock (_history.Gate)
        {
            if (_history.Levels.Count >= 12) _history.Levels.RemoveAt(0);
            _history.Levels.Add((window, key, measured));
        }
        return measured;
    }
}
