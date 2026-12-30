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

    // Include the timing header and each track in order. Workers verify the
    // same mapped samples they already visit when generating the overview.
    private static byte[] Digest(ReadOnlySpan<byte> header, byte[][] tracks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header[..24]);
        foreach (var digest in tracks) hash.AppendData(digest);
        return hash.GetHashAndReset();
    }

    private StemSet(string path, StemData? justWritten = null)
    {
        // Validate before mapping: a bad entry must not stay locked when the
        // renderer replaces it. Use the same handle for the header and the map.
        using FileStream file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        Span<byte> header = stackalloc byte[HeaderBytes];
        file.ReadExactly(header);
        if (BitConverter.ToInt32(header) != Magic)
            throw new InvalidDataException("Damaged cache file.");
        TrackCount = BitConverter.ToInt32(header[4..]);
        Frames = BitConverter.ToInt32(header[8..]);
        int samples = BitConverter.ToInt32(header[12..]);
        Seconds = BitConverter.ToDouble(header[16..]);
        if (TrackCount is not (4 or 8 or 12) || Frames <= 0 || !(Seconds > 0 && Seconds * PeaksPerSecond <= Frames)
            || file.Length != HeaderBytes + (long)TrackCount * Frames * 2)
            throw new InvalidDataException("Damaged cache file.");
        HasSamples = [.. Enumerable.Range(0, TrackCount / 4).Select(chip => (samples >> chip & 1) != 0)];
        using var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
        _view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

        Peaks = new short[TrackCount][];
        _overview = new short[TrackCount][][];
        var digests = justWritten is null ? new byte[TrackCount][] : null;
        Parallel.For(0, TrackCount, track =>
        {
            // After a render the PCM is still in RAM. Don't fault every page of the new map in too.
            using TrackRead read = justWritten is null ? ReadTrack(track) : new TrackRead(justWritten.Tracks[track].AsSpan(0, Frames));
            ReadOnlySpan<short> all = read.Samples;
            if (digests != null) digests[track] = SHA256.HashData(MemoryMarshal.AsBytes(all));
            var peaks = new short[(int)Math.Ceiling(Seconds * PeaksPerSecond)];
            for (int i = 0; i < peaks.Length; i++)
            {
                int from = (int)((long)i * Frames / peaks.Length), to = (int)((i + 1L) * Frames / peaks.Length);
                peaks[i] = PeakOf(all[from..to]);
            }
            Peaks[track] = peaks;
            _overview[track] = Levels(peaks);
        });
        if (digests != null && !Digest(header, digests).AsSpan().SequenceEqual(header[24..56]))
        {
            _view.Dispose();
            throw new InvalidDataException("Cached track checksum mismatch.");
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

    public static StemSet? TryOpen(string path)
    {
        if (!File.Exists(path))
            return null;
        try { return new StemSet(path); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
    }

    public static StemSet Save(string path, StemData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream file = File.Create(temporary))
            {
                var header = new byte[HeaderBytes];
                BitConverter.TryWriteBytes(header, Magic);
                BitConverter.TryWriteBytes(header.AsSpan(4), data.Tracks.Length);
                BitConverter.TryWriteBytes(header.AsSpan(8), data.Length);
                BitConverter.TryWriteBytes(header.AsSpan(12), data.HasSamples.Select((has, chip) => has ? 1 << chip : 0).Sum());
                BitConverter.TryWriteBytes(header.AsSpan(16), data.Seconds);
                byte[][] digests = [.. data.Tracks.Select(track => SHA256.HashData(MemoryMarshal.AsBytes(track.AsSpan(0, data.Length))))];
                Digest(header, digests).CopyTo(header, 24);
                file.Write(header);
                foreach (short[] track in data.Tracks)
                    file.Write(MemoryMarshal.AsBytes(track.AsSpan(0, data.Length)));
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return new StemSet(path, data);
    }
}
