using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <summary>
/// Rendered tracks in a file that is mapped into memory: the system keeps in RAM what
/// is being played. The service, each immutable plan and each active reader own
/// the view for as long as they need it, even across a timeline edit.
/// </summary>
public sealed unsafe class StemSet
{
    public const int PeaksPerSecond = 100;
    private const int Magic = 0x32585353;   // "SSX2"
    private const int WithOverview = 0x33585353; // SSX3 appends the peak pyramid and its checksum
    private const int HeaderBytes = 64;

    private readonly MemoryMappedViewAccessor? _view;
    private readonly LiveStems? _live;
    private int _peaksReady;

    public int TrackCount { get; }
    public int Frames { get; }
    public double Seconds { get; }
    public bool[] HasSamples { get; }

    /// <summary>
    /// The library's resampler rounds its ratio, so this is a little off the nominal
    /// rate (about 0.02 percent). Positions must be computed with it, or a long tune
    /// drifts off the grid by tens of milliseconds.
    /// </summary>
    public double SamplesPerSecond => _live?.SamplesPerSecond ?? Frames / Seconds;

    /// <summary>Still growing: tracks end where the rendering has got to.</summary>
    public bool IsLive => _live is not null;

    /// <summary>The largest magnitude in each hundredth of a second, by track.</summary>
    public short[][] Peaks { get; }
    private readonly short[][][]? _overview;

    // Each level has one eighth as many values as the preceding level. Prepared
    // once by the render worker, these levels are shared by all cuts and windows.
    private static short[][] Levels(short[] peaks)
    {
        List<short[]> levels = [peaks];
        while (peaks.Length >= 16)
        {
            var next = new short[peaks.Length / 8];
            for (int i = 0; i < next.Length; i++)
                next[i] = PeakOf(peaks.AsSpan(i * 8, 8));
            levels.Add(next);
            peaks = next;
        }
        return [.. levels];
    }

    /// <summary>Exact maximum on [first, end). Incomplete edge blocks stay at
    /// the finer resolution, so zooming cannot erase or displace transients.</summary>
    internal int RangePeak(int track, int first, int end)
    {
        short[] peaks = Peaks[track];
        first = Math.Max(first, 0);
        end = Math.Min(end, peaks.Length);
        int peak = 0, level = 0;
        if (_overview is not null)
        {
            short[][] levels = _overview[track];
            while (end - first >= 16 && level + 1 < levels.Length)
            {
                while ((first & 7) != 0) peak = Math.Max(peak, peaks[first++]);
                while ((end & 7) != 0) peak = Math.Max(peak, peaks[--end]);
                first >>= 3;
                end >>= 3;
                peaks = levels[++level];
            }
        }
        for (int i = first; i < end; i++) peak = Math.Max(peak, peaks[i]);
        return peak;
    }

    internal StemSet(LiveStems live)
    {
        _live = live;
        TrackCount = live.Tracks.Length;
        Frames = live.Tracks[0].Length;
        Seconds = live.Seconds;
        HasSamples = live.HasSamples;
        Peaks = [.. live.Tracks.Select(_ => new short[(int)Math.Ceiling(Seconds * PeaksPerSecond)])];
    }

    /// <summary>Brings the peaks of a growing set up to date. Only the user interface may call this.</summary>
    public void UpdatePeaks()
    {
        if (_live is null)
            return;
        double perPeak = SamplesPerSecond / PeaksPerSecond;
        int ready = Math.Min((int)(_live.Ready / perPeak), Peaks[0].Length);
        for (int track = 0; track < TrackCount; track++)
        {
            for (int i = _peaksReady; i < ready; i++)
                Peaks[track][i] = PeakOf(_live.Tracks[track].AsSpan((int)(i * perPeak)..(int)((i + 1) * perPeak)));
        }
        _peaksReady = Math.Max(_peaksReady, ready);
    }

    private static short PeakOf(ReadOnlySpan<short> samples)
    {
        int peak = 0;
        foreach (short sample in samples)
            peak = Math.Max(peak, Math.Abs((int)sample));
        return (short)Math.Min(peak, short.MaxValue);
    }

    // Include the timing header and each track in order. The preview has its
    // own digest tied to this header, and cannot be used as audio.
    private static byte[] Digest(ReadOnlySpan<byte> header, byte[][] tracks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header[..24]);
        foreach (var digest in tracks) hash.AppendData(digest);
        return hash.GetHashAndReset();
    }

    private static int LevelSamples(int count)
    {
        int total = count;
        while (count >= 16) total += count /= 8;
        return total;
    }

    private static short[][][] BuildOverview(int tracks, int frames, double seconds, Func<int, TrackRead> readTrack)
    {
        var result = new short[tracks][][];
        for (int track = 0; track < tracks; track++)
        {
            using var read = readTrack(track);
            var peaks = new short[(int)Math.Ceiling(seconds * PeaksPerSecond)];
            for (int i = 0; i < peaks.Length; i++)
            {
                int from = (int)((long)i * frames / peaks.Length), to = (int)((i + 1L) * frames / peaks.Length);
                peaks[i] = PeakOf(read.Samples[from..to]);
            }
            result[track] = Levels(peaks);
        }
        return result;
    }

    private static void WriteOverview(Stream file, byte[] header, short[][][] levels)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        foreach (var track in levels)
        foreach (var level in track)
        {
            var bytes = MemoryMarshal.AsBytes(level.AsSpan());
            hash.AppendData(bytes);
            file.Write(bytes);
        }
        file.Write(hash.GetHashAndReset());
    }

    private short[][][] ReadOverview(Stream file, ReadOnlySpan<byte> header, int count)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        var result = new short[TrackCount][][];
        for (int track = 0; track < TrackCount; track++)
        {
            var levels = new List<short[]>();
            for (int n = count; ; n /= 8)
            {
                short[] level = new short[n];
                var bytes = MemoryMarshal.AsBytes(level.AsSpan());
                file.ReadExactly(bytes);
                hash.AppendData(bytes);
                levels.Add(level);
                if (n < 16) break;
            }
            result[track] = [.. levels];
        }
        Span<byte> expected = stackalloc byte[32];
        file.ReadExactly(expected);
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("Cached waveform checksum mismatch.");
        return result;
    }

    internal bool DisplayOnly => _view is null && _live is null;

    private StemSet(FileStream file, bool displayOnly = false, short[][][]? justWritten = null)
    {
        // Validate before mapping: a bad entry must not stay locked when the
        // renderer replaces it. Use the same handle for the header and the map.
        Span<byte> header = stackalloc byte[HeaderBytes];
        file.ReadExactly(header);
        int version = BitConverter.ToInt32(header);
        if (version != WithOverview && (displayOnly || version != Magic))
            throw new InvalidDataException("Damaged cache file.");
        TrackCount = BitConverter.ToInt32(header[4..]);
        Frames = BitConverter.ToInt32(header[8..]);
        int samples = BitConverter.ToInt32(header[12..]);
        Seconds = BitConverter.ToDouble(header[16..]);
        if (TrackCount is not (4 or 8 or 12) || Frames <= 0 || !(Seconds > 0 && Seconds * PeaksPerSecond <= Math.Min(Frames, 16_000_000)))
            throw new InvalidDataException("Damaged cache file.");
        int count = (int)Math.Ceiling(Seconds * PeaksPerSecond);
        long pcmEnd = HeaderBytes + (long)TrackCount * Frames * 2;
        long tail = version == WithOverview ? 32 + 2L * TrackCount * LevelSamples(count) : 0;
        if (file.Length != pcmEnd + tail) throw new InvalidDataException("Damaged cache length.");
        HasSamples = [.. Enumerable.Range(0, TrackCount / 4).Select(chip => (samples >> chip & 1) != 0)];
        if (version == WithOverview)
        {
            file.Position = pcmEnd;
            _overview = justWritten ?? ReadOverview(file, header, count);
            Peaks = [.. _overview.Select(levels => levels[0])];
            if (displayOnly) return;
        }
        using var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
        _view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

        try
        {
            if (justWritten is null)
            {
                // Bounded by the two render workers. Never fan out per oscillator.
                var digests = new byte[TrackCount][];
                for (int track = 0; track < TrackCount; track++)
                {
                    using var read = ReadTrack(track);
                    digests[track] = SHA256.HashData(MemoryMarshal.AsBytes(read.Samples));
                }
                if (!Digest(header, digests).AsSpan().SequenceEqual(header[24..56]))
                    throw new InvalidDataException("Cached track checksum mismatch.");
            }
            _overview ??= BuildOverview(TrackCount, Frames, Seconds, ReadTrack);
            Peaks = [.. _overview.Select(levels => levels[0])];
        }
        catch
        {
            _view.Dispose();
            throw;
        }
    }

    /// <summary>A bounded, allocation-free borrow. Never leave a permanent AcquirePointer reference on the view.</summary>
    internal readonly ref struct TrackRead
    {
        private readonly SafeMemoryMappedViewHandle? _handle;
        public ReadOnlySpan<short> Samples { get; }

        internal TrackRead(ReadOnlySpan<short> samples) => Samples = samples;

        internal TrackRead(MemoryMappedViewAccessor view, int track, int frames)
        {
            _handle = view.SafeMemoryMappedViewHandle;
            byte* start = null;
            _handle.AcquirePointer(ref start);
            Samples = new((short*)(start + view.PointerOffset + HeaderBytes) + (long)track * frames, frames);
        }

        public void Dispose() => _handle?.ReleasePointer();
    }

    internal TrackRead ReadTrack(int track)
    {
        if (DisplayOnly) throw new InvalidOperationException("A display preview has no verified audio.");
        ArgumentOutOfRangeException.ThrowIfNegative(track);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(track, TrackCount);
        return _live is null ? new TrackRead(_view!, track, Frames) : new TrackRead(_live.Tracks[track].AsSpan(0, _live.Ready));
    }

    /// <summary>Snapshot for inspection. A span passed outside the reader must own its backing storage.</summary>
    public ReadOnlySpan<short> Track(int track)
    {
        using TrackRead read = ReadTrack(track);
        return _live is null ? read.Samples.ToArray() : read.Samples;
    }

    public static StemSet? TryOpen(string path) => TryOpen(path, false);

    internal static StemSet? TryOpen(string path, bool displayOnly)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return new StemSet(file, displayOnly);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static StemSet Save(string path, StemData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        var levels = BuildOverview(data.Tracks.Length, data.Length, data.Seconds, i => new TrackRead(data.Tracks[i].AsSpan(0, data.Length)));
        StemSet? mapped = null;
        var file = File.Open(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        try
        {
            using (file)
            {
                var header = new byte[HeaderBytes];
                BitConverter.TryWriteBytes(header, WithOverview);
                BitConverter.TryWriteBytes(header.AsSpan(4), data.Tracks.Length);
                BitConverter.TryWriteBytes(header.AsSpan(8), data.Length);
                BitConverter.TryWriteBytes(header.AsSpan(12), data.HasSamples.Select((has, chip) => has ? 1 << chip : 0).Sum());
                BitConverter.TryWriteBytes(header.AsSpan(16), data.Seconds);
                byte[][] digests = [.. data.Tracks.Select(track => SHA256.HashData(MemoryMarshal.AsBytes(track.AsSpan(0, data.Length))))];
                Digest(header, digests).CopyTo(header, 24);
                file.Write(header);
                foreach (short[] track in data.Tracks)
                    file.Write(MemoryMarshal.AsBytes(track.AsSpan(0, data.Length)));
                WriteOverview(file, header, levels);
                // Only trust the in-memory peaks on our own handle. Another
                // writer can replace the cache path immediately on publication.
                file.Position = 0;
                mapped = new StemSet(file, justWritten: levels);
            }
            File.Move(temporary, path, overwrite: true);
            return mapped;
        }
        catch
        {
            mapped?._view?.Dispose();
            File.Delete(temporary);
            throw;
        }
    }
}
