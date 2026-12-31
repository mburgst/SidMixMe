using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SidMixMe.Files;

namespace SidMixMe.Audio;

/// <summary>One private PCM prefix per queued output, shared by all its encoders.
/// A committed sidecar covers only bytes flushed before its atomic replacement.
/// A crash may leave an uncommitted tail. It is never offered to an encoder.</summary>
internal sealed class ExportResume : IDisposable
{
    private readonly FileStream _data;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly string _state;
    private readonly byte[] _identity;
    private readonly ExportWindow _window;
    private readonly int _stride;
    internal bool Disabled { get; private set; }
    internal long Next { get; private set; }
    internal bool Packed => _stride == 6;
    internal MixRenderer Renderer { get; private set; } = new(Player.SampleRate);

    private ExportResume(string path, string identity, ExportWindow window, float gain, bool packed)
    {
        _state = path + ".state";
        _window = window;
        _stride = packed ? 6 : 8;
        // The small state blob stores native DSP arrays. Never import it from a
        // different binary, processor family, output window, gain or source mix.
        string key = FormattableString.Invariant($"{typeof(MixRenderer).Module.ModuleVersionId:N}/{RuntimeInformation.ProcessArchitecture}/{identity}/{window.Start}/{window.End}/{gain:R}/{_stride}");
        _identity = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        _data = new(path + ".pcm", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 131072);
    }

    internal static ExportResume? Open(string? prefix, int part, string identity, ExportWindow window,
        float gain, bool packed, double reserveMiB, Action poll)
    {
        if (prefix is null) return null;
        string path = prefix + "-" + part.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ExportResume? resume = null;
        try
        {
            if (Directory.CreateDirectory(Path.GetDirectoryName(path)!).Attributes.HasFlag(FileAttributes.ReparsePoint))
                return null;
            resume = new(path, identity, window, gain, packed);
            if (!resume.Restore(poll))
            {
                resume._hash.GetHashAndReset();
                resume._data.SetLength(0);
                resume._data.Position = 0;
            }
            // Recovery is optional. Do not prevent an export to another volume
            // when the application data volume has little room left.
            double more = ((window.End - window.Start) * (double)resume._stride - resume._data.Length) / 1048576;
            if (AudioExportOptions.AvailableMiB(path) < more + reserveMiB + 16)
            {
                resume.Dispose();
                return null;
            }
            return resume;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            resume?.Dispose();
            return null;
        }
        catch
        {
            resume?.Dispose();
            throw;
        }
    }

    private bool Restore(Action poll)
    {
        if (!File.Exists(_state) || new FileInfo(_state).Length is < 104 or > 1048576) return false;
        byte[] raw = File.ReadAllBytes(_state);
        if (raw.Length < 104 || !SHA256.HashData(raw.AsSpan(0, raw.Length - 32)).AsSpan().SequenceEqual(raw.AsSpan(raw.Length - 32))) return false;
        using var stream = new MemoryStream(raw, 0, raw.Length - 32, false);
        using var reader = new BinaryReader(stream);
        try
        {
            if (!reader.ReadBytes(32).AsSpan().SequenceEqual(_identity)) return false;
            long next = reader.ReadInt64();
            if (next <= _window.Start || next > _window.End || next != _window.End && next % ExportWindow.Block != 0) return false;
            long bytes = checked((next - _window.Start) * _stride);
            if (_data.Length < bytes) return false;
            var digest = reader.ReadBytes(32);
            var mixer = new MixRenderer(Player.SampleRate);
            if (next != _window.End) mixer.LoadState(reader, next);
            if (stream.Position != stream.Length) return false;
            var chunk = new byte[131072];
            while (_data.Position < bytes)
            {
                poll();
                int count = (int)Math.Min(chunk.Length, bytes - _data.Position);
                _data.ReadExactly(chunk.AsSpan(0, count));
                _hash.AppendData(chunk, 0, count);
            }
            if (!_hash.GetCurrentHash().AsSpan().SequenceEqual(digest)) return false;
            _data.SetLength(bytes);
            _data.Position = 0;
            Renderer = mixer;
            Next = next;
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    internal void Read(Span<byte> buffer) => _data.ReadExactly(buffer);

    internal void Append(ReadOnlySpan<byte> data, long next, MixRenderer mixer)
    {
        if (Disabled) return;
        try { Commit(data, next, mixer); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The last atomically published prefix is still usable. A full
            // recovery volume must not cause a separate output volume to fail.
            Disabled = true;
        }
    }

    private void Commit(ReadOnlySpan<byte> data, long next, MixRenderer mixer)
    {
        _data.Write(data);
        _hash.AppendData(data);
        // First checkpoint after about 1.5 s, then every 12 s. Completed PCM
        // remains useful if encoding another format or publishing fails later.
        if (next != _window.End && next % (128 * ExportWindow.Block) != 0 &&
            (Next != 0 || next - _window.Start < 16 * ExportWindow.Block)) return;
        var copy = next == _window.End ? null : mixer.Checkpoint();
        if (next != _window.End && copy is null) return;
        _data.Flush(true);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(_identity);
        writer.Write(next);
        writer.Write(_hash.GetCurrentHash());
        copy?.SaveState(writer);
        writer.Write(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
        string tmp = _state + ".tmp";
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.WriteTo(file);
            file.Flush(true);
        }
        File.Move(tmp, _state, overwrite: true);
        Next = next;
    }

    internal static void Prune(string folder, HashSet<Guid> keep)
    {
        try
        {
            var root = new DirectoryInfo(folder);
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var file in root.EnumerateFiles())
            {
                string name = file.Name;
                if (name.Length <= 34 || name[32] != '-' || !Guid.TryParseExact(name.AsSpan(0, 32), "N", out var id)
                    || keep.Contains(id) || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                int dot = name.IndexOf('.', 33);
                if (dot <= 33 || !int.TryParse(name.AsSpan(33, dot - 33), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out _) ||
                    name[dot..] is not (".state" or ".pcm" or ".state.tmp")) continue;
                file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void Remove(string? prefix)
    {
        if (prefix is null) return;
        string folder = Path.GetDirectoryName(prefix)!;
        try
        {
            if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var file in Directory.EnumerateFiles(folder, Path.GetFileName(prefix) + "-*"))
            {
                string suffix = file[(prefix.Length + 1)..];
                int dot = suffix.IndexOf('.');
                if (dot > 0 && int.TryParse(suffix.AsSpan(0, dot), out _) &&
                    suffix[dot..] is ".state" or ".pcm" or ".state.tmp") File.Delete(file);
            }
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _hash.Dispose();
        try { _data.Dispose(); }
        catch (IOException) when (Disabled) { }
    }
}
