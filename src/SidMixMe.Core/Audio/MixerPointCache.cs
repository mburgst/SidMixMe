using System.Globalization;
using System.Security.Cryptography;

namespace SidMixMe.Audio;

/// <summary>Disposable range checkpoints. Queue recovery has a different lifetime and
/// a different directory. Store only ordinal-based DSP state, never a project path.</summary>
internal static class MixerPointCache
{
    internal static string Folder => Path.Combine(AppFolders.Cache, "mixer");
    private const int Limit = 256, MaxBytes = 128 * 1024;
    private const string Extension = ".mixpt";
    private static readonly Lock Gate = new();

    private static IEnumerable<(FileInfo File, long Frame, string Key)> Files()
    {
        var dir = new DirectoryInfo(Folder);
        if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) yield break;
        foreach (var file in dir.EnumerateFiles("*" + Extension))
        {
            string name = file.Name;
            if (name.Length != 17 + 64 + Extension.Length || name[16] != '-' ||
                !long.TryParse(name.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long frame) ||
                frame <= 0 || frame % ExportWindow.Block != 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            string key = name.Substring(17, 64);
            if (key.All(char.IsAsciiHexDigit)) yield return (file, frame, key);
        }
    }

    internal static long Bytes
    {
        get { lock (Gate) return Files().Sum(entry => entry.File.Length); }
    }

    internal static void Clear()
    {
        lock (Gate)
            foreach (var entry in Files()) entry.File.Delete();
    }

    internal static byte[]? Encode(MixRenderer state, string key, IReadOnlyDictionary<string, int> ordinals)
    {
        using var buffer = new MemoryStream(32 * 1024);
        buffer.Position = 32;
        buffer.Write(Convert.FromHexString(key));
        using var writer = new BinaryWriter(buffer);
        if (!state.TrySaveState(writer, ordinals)) return null;
        Span<byte> data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        SHA256.HashData(data[32..], data[..32]);
        return data.ToArray();
    }

    internal static MixRenderer? Decode(byte[] data, string key, long frame, string[] ids)
    {
        if (data.Length is <= 64 or > MaxBytes ||
            !Convert.FromHexString(key).AsSpan().SequenceEqual(data.AsSpan(32, 32)) ||
            !SHA256.HashData(data.AsSpan(32)).AsSpan().SequenceEqual(data.AsSpan(0, 32))) return null;
        using var stream = new MemoryStream(data, 64, data.Length - 64, false);
        using var reader = new BinaryReader(stream);
        var renderer = new MixRenderer(Player.SampleRate);
        renderer.LoadState(reader, frame, ids);
        return stream.Position == stream.Length ? renderer : null;
    }

    // Only try files with both the requested frame range and the correct audio
    // prefix. If the nearest one is damaged, an earlier checkpoint may still fit.
    internal static (long Frame, MixRenderer? State) Latest(long after, long start, Func<long, string> keyAt, string[] ids)
    {
        try
        {
            lock (Gate)
                foreach (var (file, frame, key) in Files().Where(p => p.Frame > after && p.Frame <= start)
                    .OrderByDescending(p => p.Frame))
                {
                    if (key != keyAt(frame) || file.Length is <= 64 or > MaxBytes) continue;
                    try
                    {
                        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                        byte[] data = new byte[file.Length];
                        stream.ReadExactly(data);
                        if (stream.Length == data.Length && Decode(data, key, frame, ids) is { } state)
                            return (frame, state);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                        or ArgumentException or FormatException or OverflowException) { }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return default;
    }

    internal static void Store(string key, long frame, byte[] data)
    {
        if (data.Length > MaxBytes) return;
        string path = Path.Combine(Folder, $"{frame:X16}-{key}{Extension}");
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
                foreach (var entry in Files().OrderByDescending(p => p.File.LastWriteTimeUtc).Skip(Limit))
                    entry.File.Delete();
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
