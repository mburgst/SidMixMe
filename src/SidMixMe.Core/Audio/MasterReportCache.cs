using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SidMixMe.Audio;

/// <summary>Verified measurements only, never raw samples or project paths.
/// A corrupt or incompatible entry always falls back to the full stereo scan.</summary>
internal static class MasterReportCache
{
    // Keep reports for a full 250-song set and its separate tracks, while
    // bounding the combined size even for recordings with many warnings.
    private const int Limit = 512, MaxBytes = 2 * 1024 * 1024, Budget = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Format = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals // silence has a -infinity peak
    };
    internal static string Folder => Path.Combine(AppFolders.Cache, "loudness");
    internal static string Key(string machine, string plan, ExportWindow window)
    {
        string runtime = $"{RuntimeInformation.ProcessArchitecture}/{System.Numerics.Vector<float>.Count}/{Environment.Version}";
        string id = FormattableString.Invariant($"{typeof(MasterCheck).Module.ModuleVersionId:N}/{runtime}/{machine}/{plan}/{window.Start}/{window.End}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    }

    private static IEnumerable<FileInfo> Files()
    {
        var dir = new DirectoryInfo(Folder);
        return !dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint) ? [] :
            dir.EnumerateFiles("*.levels").Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && f.Name.Length == 71 && f.Name[..64].All(char.IsAsciiHexDigit));
    }

    internal static long Bytes => Files().Sum(f => f.Length);

    internal static void Clear()
    {
        foreach (var file in Files()) file.Delete();
    }

    internal static MasterReport? Read(string key)
    {
        try
        {
            var file = new FileInfo(Path.Combine(Folder, key + ".levels"));
            if (!file.Exists || file.Length is <= 64 or > MaxBytes || file.LinkTarget != null) return null;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var contents = new byte[file.Length];
            stream.ReadExactly(contents);
            if (!SHA256.HashData(contents.AsSpan(32)).AsSpan().SequenceEqual(contents.AsSpan(0, 32)) ||
                !Convert.FromHexString(key).AsSpan().SequenceEqual(contents.AsSpan(32, 32))) return null;
            var report = JsonSerializer.Deserialize<MasterReport>(contents.AsSpan(64), Format);
            if (report is not { Issues: not null } || report.Lufs is double level && !double.IsFinite(level)
                || !double.IsFinite(report.TruePeakDb) && !double.IsNegativeInfinity(report.TruePeakDb)
                || !double.IsFinite(report.ReductionDb) || report.ReductionDb < 0 ||
                report.Issues.Any(i => i is null || i.Message is null || i.At < 0 || !double.IsFinite(i.At)
                    || i.Duration < 0 || !double.IsFinite(i.Duration) || i.Magnitude is double n && !double.IsFinite(n))) return null;
            return report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void Store(string key, MasterReport report)
    {
        string name = Path.Combine(Folder, key + ".levels"), temp = name + $".{Guid.NewGuid():N}.tmp";
        try
        {
            if (Directory.CreateDirectory(Folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            using var buffer = new MemoryStream();
            buffer.Position = 32;
            buffer.Write(Convert.FromHexString(key));
            JsonSerializer.Serialize(buffer, report, Format);
            if (buffer.Length > MaxBytes) return;
            Span<byte> data = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            SHA256.HashData(data[32..], data[..32]);
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(data);
            File.Move(temp, name, overwrite: true);
            long total = 0;
            int count = 0;
            foreach (var file in Files().OrderByDescending(f => f.LastWriteTimeUtc))
            {
                total += file.Length;
                if (++count > Limit || total > Budget) file.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
