using System.Globalization;
using System.Security.Cryptography;

namespace SidMixMe.Audio;

/// <summary>Disposable range checkpoints. Queue recovery has a different lifetime and
/// a different directory. Store only ordinal-based DSP state, never a project path.</summary>
internal static class MixerPointCache
{
    internal static string Folder => Path.Combine(AppFolders.Cache, "mixer");
    private const int Limit = 256, MaxBytes = 128 * 1024;
    private const string Extension = ".mixpt", ScanExtension = ".scanpt";
    private const int ScanLimit = 96, MaxScanBytes = 4 * 1024 * 1024, ScanBudget = 32 * 1024 * 1024;
    private static readonly Lock Gate = new();

    private static IEnumerable<(FileInfo File, long Frame, string Key)> Files(string extension)
    {
        var dir = new DirectoryInfo(Folder);
        if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) yield break;
        foreach (var file in dir.EnumerateFiles("*" + extension))
        {
            string name = file.Name;
            if (name.Length != 17 + 64 + extension.Length || name[16] != '-' ||
                !long.TryParse(name.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long frame) ||
                frame <= 0 || frame % ExportWindow.Block != 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            string key = name.Substring(17, 64);
            if (key.All(char.IsAsciiHexDigit)) yield return (file, frame, key);
        }
    }

    internal static long Bytes
    {
        get { lock (Gate) return Files(Extension).Concat(Files(ScanExtension)).Sum(entry => entry.File.Length); }
    }

    internal static void Clear(bool scansOnly = false)
    {
        lock (Gate)
        {
            foreach (var entry in Files(ScanExtension)) entry.File.Delete();
            if (!scansOnly)
                foreach (var entry in Files(Extension)) entry.File.Delete();
        }
    }

    internal static byte[]? Encode(MixRenderer state, string key, IReadOnlyDictionary<string, int> ordinals,
        MasterCheck? meter = null)
    {
        using var buffer = new MemoryStream(32 * 1024);
        buffer.Position = 32;
        buffer.Write(Convert.FromHexString(key));
        using var writer = new BinaryWriter(buffer);
        if (!state.TrySaveState(writer, ordinals)) return null;
        meter?.SaveState(writer);
        if (buffer.Length > (meter == null ? MaxBytes : MaxScanBytes)) return null;
        Span<byte> data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        SHA256.HashData(data[32..], data[..32]);
        return data.ToArray();
    }

    internal static MixRenderer? Decode(byte[] data, string key, long frame, string[] ids) =>
        Decode(data, key, frame, ids, false, out _);

    internal static MixRenderer? Decode(byte[] data, string key, long frame, string[] ids, bool scan, out MasterCheck? meter)
    {
        meter = null;
        if (data.Length <= 64 || data.Length > (scan ? MaxScanBytes : MaxBytes) ||
            !Convert.FromHexString(key).AsSpan().SequenceEqual(data.AsSpan(32, 32)) ||
            !SHA256.HashData(data.AsSpan(32)).AsSpan().SequenceEqual(data.AsSpan(0, 32))) return null;
        using var stream = new MemoryStream(data, 64, data.Length - 64, false);
        using var reader = new BinaryReader(stream);
        var renderer = new MixRenderer(Player.SampleRate);
        renderer.LoadState(reader, frame, ids);
        if (scan) meter = MasterCheck.LoadState(reader, frame);
        return stream.Position == stream.Length ? renderer : null;
    }

    // Only try files with both the requested frame range and the correct audio
    // prefix. If the nearest one is damaged, an earlier checkpoint may still fit.
    internal static (long Frame, MixRenderer? State, MasterCheck? Meter) Latest(long after, long start, Func<long, string> keyAt, string[] ids, bool scan = false)
    {
        try
        {
            lock (Gate)
                foreach (var (file, frame, key) in Files(scan ? ScanExtension : Extension).Where(p => p.Frame > after && p.Frame <= start)
                    .OrderByDescending(p => p.Frame))
                {
                    if (key != keyAt(frame) || file.Length <= 64 || file.Length > (scan ? MaxScanBytes : MaxBytes)) continue;
                    try
                    {
                        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                        byte[] data = new byte[file.Length];
                        stream.ReadExactly(data);
                        if (stream.Length == data.Length && Decode(data, key, frame, ids, scan, out var meter) is { } state)
                            return (frame, state, meter);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                        or ArgumentException or FormatException or OverflowException) { }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return default;
    }

    internal static void Store(string key, long frame, byte[] data, bool scan = false)
    {
        if (data.Length > (scan ? MaxScanBytes : MaxBytes)) return;
        string extension = scan ? ScanExtension : Extension;
        string path = Path.Combine(Folder, $"{frame:X16}-{key}{extension}");
        string temporary = path + $".{Guid.NewGuid():N}.tmp";
        bool created = false;
        lock (Gate)
        {
            try
            {
                if (Directory.CreateDirectory(Folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
                using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    file.Write(data);
                }
                File.Move(temporary, path, overwrite: true);
                created = false;
                long bytes = 0;
                int count = 0;
                foreach (var entry in Files(extension).OrderByDescending(p => p.File.LastWriteTimeUtc))
                {
                    bytes += entry.File.Length;
                    if (++count > (scan ? ScanLimit : Limit) || scan && bytes > ScanBudget) entry.File.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally
            {
                if (created)
                {
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }
}
