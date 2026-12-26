using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <summary>
/// Rendered tracks in a file that is mapped into memory: the system keeps in RAM what
/// is being played. A set stays mapped until the program ends, because the audio
/// thread may be reading it.
/// </summary>
public sealed unsafe class StemSet
{
    public const int PeaksPerSecond = 100;
    private const int Magic = 0x31585353;   // "SSX1"
    private const int HeaderBytes = 64;

    private readonly MemoryMappedFile? _file;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly LiveStems? _live;
    private int _peaksReady;
    private readonly short* _samples;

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

    private StemSet(string path)
    {
        long length = new FileInfo(path).Length;
        _file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        _view = _file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* start = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        start += _view.PointerOffset;
        if (length < HeaderBytes || *(int*)start != Magic)
            throw new InvalidDataException("Damaged cache file.");
        TrackCount = *(int*)(start + 4);
        Frames = *(int*)(start + 8);
        int samples = *(int*)(start + 12);
        Seconds = *(double*)(start + 16);
        if (TrackCount is < 4 or > 12 || Frames <= 0 || !(Seconds > 0) || length != HeaderBytes + (long)TrackCount * Frames * 2)
            throw new InvalidDataException("Damaged cache file.");
        HasSamples = [.. Enumerable.Range(0, TrackCount / 4).Select(chip => (samples >> chip & 1) != 0)];
        _samples = (short*)(start + HeaderBytes);

        Peaks = new short[TrackCount][];
        Parallel.For(0, TrackCount, track =>
        {
            ReadOnlySpan<short> all = Track(track);
            var peaks = new short[(int)Math.Ceiling(Seconds * PeaksPerSecond)];
            for (int i = 0; i < peaks.Length; i++)
            {
                int from = (int)((long)i * Frames / peaks.Length), to = (int)((i + 1L) * Frames / peaks.Length);
                peaks[i] = PeakOf(all[from..to]);
            }
            Peaks[track] = peaks;
        });
    }

    public ReadOnlySpan<short> Track(int track) => _live is not null
        ? _live.Tracks[track].AsSpan(0, _live.Ready)
        : new(_samples + (long)track * Frames, Frames);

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
        return new StemSet(path);
    }
}
