using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using SidMixMe.Sid;

namespace SidMixMe.Audio;

/// <summary>Source bus writes before arranging or choosing a sound engine.
/// A failed read or write never prevents the user from hearing the tune.</summary>
internal sealed class RecordingCache(string folder, StemCache cache, C64Roms roms)
{
    // Bump when startup options, clock conventions or wire encoding change.
    private const int Version = 1;
    private const int MaxWrites = 16 * 1024 * 1024;
    // Stem files may be opened before a recording is requested. Both caches
    // must distinguish the same emulator build and ROM configuration.
    internal string MachineId { get; } = Hash(Encoding.UTF8.GetBytes(
        $"{typeof(SidPlayFp.SidModel).Module.ModuleVersionId:N}-" +
        $"{Hash(roms.Kernal)}-{Hash(roms.Basic)}-{Hash(roms.Chargen)}"));
    private int _hits;
    public int Hits => Volatile.Read(ref _hits);

    private static string Hash(byte[]? data) => data is null ? "-" : Convert.ToHexString(SHA256.HashData(data));

    public SidRecording Get(byte[] data, int song, double length, CancellationToken cancel, Action<SidRecording>? progress = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (cache.Limit == 0) return SidRecording.Record(data, song, length, roms, cancel, progress);
        string identity = FormattableString.Invariant($"{Version}-{MachineId}-{Hash(data)}-{song}-{length:R}");
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        string path = Path.Combine(folder, Convert.ToHexStringLower(key) + ".sidrec");
        try
        {
            if (File.Exists(path) && Read(path, key, length, cancel) is { } hit)
            {
                Interlocked.Increment(ref _hits);
                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return hit;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException or FormatException)
        {
            // A truncated, corrupt or incompatible entry is replaced atomically below.
        }

        var result = SidRecording.Record(data, song, length, roms, cancel, progress);
        if (result.Writes.Length > MaxWrites) return result;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(folder);
            Write(temp, key, result, cancel);
            cancel.ThrowIfCancellationRequested();
            if (new FileInfo(temp).Length <= cache.Limit)
            {
                File.Move(temp, path, overwrite: true);
                _ = cache.Refresh();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    private static void Write(string path, byte[] key, SidRecording source, CancellationToken cancel)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new BinaryWriter(new BufferedStream(gzip, 65536));
        writer.Write(Version);
        writer.Write(key);
        writer.Write(source.CpuHz);
        writer.Write(source.StartCycle);
        writer.Write(source.EndCycle);
        writer.Write(source.Songs);
        writer.Write(source.Song);
        writer.Write(source.HasOpl);
        writer.Write(source.Chips.Count);
        foreach (var chip in source.Chips) writer.Write((byte)chip);
        writer.Write(source.Writes.Length);
        long cycle = 0;
        for (int i = 0; i < source.Writes.Length; i++)
        {
            if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
            SidWrite write = source.Writes[i];
            writer.Write7BitEncodedInt64(write.Cycle - cycle);
            cycle = write.Cycle;
            writer.Write(write.Chip);
            writer.Write(write.Register);
            writer.Write(write.Value);
        }
    }

    private static SidRecording? Read(string path, byte[] key, double length, CancellationToken cancel)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var buffer = new BufferedStream(gzip, 65536);
        using var reader = new BinaryReader(buffer);
        if (reader.ReadInt32() != Version || !reader.ReadBytes(key.Length).AsSpan().SequenceEqual(key)) return null;
        double hz = reader.ReadDouble();
        long start = reader.ReadInt64(), end = reader.ReadInt64();
        int songs = reader.ReadInt32(), song = reader.ReadInt32();
        bool opl = reader.ReadBoolean();
        int size = reader.ReadInt32();
        if (size is < 1 or > 3 || !(hz is > 900000 and < 1100000) || start < 0 || start > 60 * hz ||
            end != checked(start + (long)Math.Round(length * hz, MidpointRounding.AwayFromZero))) return null;
        var chips = new SidModel[size];
        for (int i = 0; i < size; i++)
        {
            chips[i] = (SidModel)reader.ReadByte();
            if (!Enum.IsDefined(chips[i])) return null;
        }
        int count = reader.ReadInt32();
        if (count < size || count > MaxWrites || count > end + 100000) return null;
        var writes = new SidWrite[count];
        long cycle = 0;
        for (int i = 0; i < writes.Length; i++)
        {
            if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
            long delta = reader.Read7BitEncodedInt64();
            byte chip = reader.ReadByte(), register = reader.ReadByte();
            if (delta < 0 || chip >= size || register >= 32) return null;
            cycle = checked(cycle + delta);
            writes[i] = new SidWrite { Cycle = cycle, Chip = chip, Register = register, Value = reader.ReadByte() };
        }
        if (buffer.ReadByte() != -1) return null; // read to EOF to validate the gzip checksum
        return new SidRecording
        {
            CpuHz = hz, StartCycle = start, EndCycle = end, Songs = songs, Song = song,
            HasOpl = opl, Chips = chips, Writes = writes
        };
    }
}
