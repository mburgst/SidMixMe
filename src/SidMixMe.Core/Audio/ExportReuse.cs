using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Levels and mixer state depend on rendered sound, not on editor metadata.
/// On a restart both caches are tied to the same runtime, SID engine and ROM set.</summary>
internal sealed partial class ExportReuse
{
    private static readonly ConditionalWeakTable<StemService, History> Histories = new();
    internal static (int Levels, int Points) Count(StemService stems)
    {
        if (!Histories.TryGetValue(stems, out var history)) return default;
        lock (history.Gate) return (history.Levels.Count, history.Points.Count + history.Scans.Count);
    }

    internal static void Clear(StemService stems, bool levels)
    {
        if (levels) MasterReportCache.Clear();
        MixerPointCache.Clear(scansOnly: levels);
        if (!Histories.TryGetValue(stems, out var history)) return;
        lock (history.Gate)
        {
            if (levels) history.Levels.Clear();
            else history.Points.Clear();
            history.Scans.Clear();
        }
    }
    private sealed class History
    {
        internal readonly Lock Gate = new();
        internal readonly List<(long At, string Key, byte[] State)> Points = [];
        internal readonly List<(ExportWindow Window, string Key, MasterReport Report)> Levels = [];
        internal readonly List<ScanPoint> Scans = [];
    }

    private readonly History _history;
    internal RenderBudget Budget { get; }
    internal long PinnedFrame => _anchor?.Frame ?? 0;
    private readonly (long First, string Key)[] _prefixes;
    private readonly string _empty;
    private readonly string _machine;
    private readonly string[] _ids;
    private readonly Dictionary<string, int> _ordinals = new(StringComparer.Ordinal);

    // A verified, private copy survives cache eviction between preparation,
    // measurement and encoding. A sparse plan must never restart at frame zero.
    private (long Frame, byte[] Data)? _anchor;

    public ExportReuse(StemService stems, MixPlan plan, IReadOnlyDictionary<string, string> verified)
        : this(stems, plan.Gain, [.. plan.Clips.Select(p => (p.Clip, p.ArrangedKey))], verified) { }

    internal ExportReuse(StemService stems, double gain, (Clip Clip, string? ArrangedKey)[] inputs,
        IReadOnlyDictionary<string, string> verified)
    {
        _history = Histories.GetValue(stems, static _ => new History());
        Budget = stems.Budget;
        _machine = stems.MachineId;
        _ids = [.. inputs.Select(p => p.Clip.Id)];
        for (int j = 0; j < _ids.Length; j++) _ordinals.TryAdd(_ids[j], j);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("verified-sources/1"u8);
        hash.AppendData(BitConverter.GetBytes(StemService.FormatVersion));
        hash.AppendData(BitConverter.GetBytes(gain));
        _empty = Convert.ToHexString(hash.GetCurrentHash());
        _prefixes = new (long, string)[inputs.Length];
        // Hash each audible contribution in playback order. A voice exchange
        // changes its host, so include its routing and verified inputs from the
        // host's first frame. Preserve the order used by DjMix.DuckSamples.
        var replacements = inputs.Index()
            .Where(p => p.Item.Clip.Sample is { Layer: false, HostVoice: >= 1 and <= 9 })
            .ToLookup(p => p.Item.Clip.Sample!.HostId);
        int i = 0;
        foreach (var (ordinal, slot) in inputs.Index().OrderBy(p => p.Item.Clip.Start))
        {
            var c = slot.Clip;
            Append(ordinal, slot);
            if (c.Sample is null)
                foreach (var (index, insert) in replacements[c.Id])
                {
                    hash.AppendData("duck/1"u8);
                    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        insert.Clip.Sample!.HostVoice, active = c.RoleMap is { Active: true },
                        from = c.FadeIn?.To, to = c.FadeOut?.From,
                        manual = c.Tracks.Select(t => t.Volume.Points.Any(p => p.Dj == DjSide.None))
                    }));
                    Append(index, insert);
                }
            long first = (long)Math.Ceiling(c.Start * Player.SampleRate);
            _prefixes[i++] = (first, Convert.ToHexString(hash.GetCurrentHash()));
        }

        void Append(int ordinal, (Clip Clip, string? ArrangedKey) slot)
        {
            var c = slot.Clip;
            // Only keep effective playback inputs. The SID digest identifies the song
            // across renames. Clip IDs route state by ordinal, including repeated tunes.
            // MixPlan pads missing voices with default controls. Those empty
            // trailing entries are immaterial when looking up a point before PCM.
            int tracks = c.Tracks.FindLastIndex(t => t.Mute || t.Solo || t.Gain != 1 ||
                t.Volume.Points.Count != 0 || t.Loop is not null) + 1;
            var input = new
            {
                ordinal, route = _ordinals[c.Id], source = verified[c.File], c.Song, c.Length, c.Start, c.In, c.Out,
                sound = c.Sound?.Reduced, slot.ArrangedKey, stretch = c.KeepPitch && c.ChangesTempo,
                c.Speed, tempo = PlaybackShape.Points(c.Tempo), c.Semitones, c.Loop,
                c.LevelFactor, c.Gain, c.LevelCuts, volume = PlaybackShape.Points(c.Volume),
                bass = Eq(c.Bass), mid = Eq(c.Mid), treble = Eq(c.Treble),
                c.Filter, filterCurve = PlaybackShape.Points(c.FilterCurve),
                echo = c.FadeOut is { Echo: true } echo ? new { echo.From, echo.To, bpm = c.Bpm ?? 120 } : null,
                enter = Voice(c.FadeIn), leave = Voice(c.FadeOut), roles = c.RoleMap?.Audible,
                tracks = c.Tracks.Take(tracks).Select(t => new
                {
                    t.Mute, t.Solo, t.Gain, volume = PlaybackShape.Points(t.Volume), loop = PlaybackShape.Loop(t.Loop)
                })
            };
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(input));
        }

        static object Eq(Band band) => new { band.Gain, curve = PlaybackShape.Points(band.Curve) };
        static object? Voice(BlendMark? fade) => fade?.Voice == null ? null : new { fade.From, fade.To, fade.Voice };
    }

    private string Prefix(long frame)
    {
        // Upper boundary of the audible prefix, including simultaneous starts.
        long until = frame + Limiter.Delay;
        int lo = 0, hi = _prefixes.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_prefixes[mid].First < until) lo = mid + 1;
            else hi = mid;
        }
        return lo > 0 ? _prefixes[lo - 1].Key : _empty;
    }

    private string PointKey(long frame) => MasterReportCache.Key(_machine, "mixer/" + Prefix(frame), new(frame, frame));

    internal long Pin(long start)
    {
        if (start < ExportWindow.Block || _ordinals.Count != _ids.Length) return 0;
        var renderer = new MixRenderer(Player.SampleRate);
        long frame = Resume(start, ref renderer);
        if (frame == 0 || MixerPointCache.Encode(renderer, PointKey(frame), _ordinals) is not { } data) return 0;
        _anchor = (frame, data);
        return frame;
    }

    // Private trials change only a gain envelope, starting well after the
    // requested lead-in. Share that verified lead-in across all half-dB
    // trials without publishing their temporary mixer states to disk.
    internal void SeedLevelTrial(ExportReuse original, long start)
    {
        if (start < ExportWindow.Block || !_ids.SequenceEqual(original._ids) || _ordinals.Count != _ids.Length) return;
        var renderer = new MixRenderer(Player.SampleRate);
        long frame = original.Resume(start, ref renderer);
        if (frame > 0 && MixerPointCache.Encode(renderer, PointKey(frame), _ordinals) is { } data)
            _anchor = (frame, data);
    }

    internal long Resume(long start, ref MixRenderer renderer)
    {
        if (_anchor is { } anchor && anchor.Frame <= start)
        {
            renderer = MixerPointCache.Decode(anchor.Data, PointKey(anchor.Frame), anchor.Frame, _ids)
                ?? throw new InvalidDataException("Invalid prepared mixer checkpoint.");
            return anchor.Frame;
        }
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
