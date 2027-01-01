using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal sealed partial class AudioExportQueue
{
    // One immutable mix per content identity. The journal's atomic replacement
    // remains the commit point. Saving order or progress never serialises a mix.
    private sealed record Digest(string Id);
    private readonly ConditionalWeakTable<string, Digest> _snapshotIds = new();
    private HashSet<string> _published = [], _stored = [];
    private string SnapshotFolder => _path + ".mixes";
    internal int SnapshotWrites { get; private set; }

    private static bool ValidId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);
    private string MixPath(string id) => Path.Combine(SnapshotFolder, id + ".sidmix");

    private SavedExport Externalize(SavedExport saved, HashSet<string> next, HashSet<string> valid)
    {
        if (string.IsNullOrEmpty(saved.Snapshot))
        {
            // A damaged snapshot is kept until its failed job is dismissed.
            if (saved.SnapshotId is { } missing && ValidId(missing)) next.Add(missing);
            return saved;
        }

        string id = _snapshotIds.GetValue(saved.Snapshot, static text =>
            new Digest(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))))).Id;
        next.Add(id);
        if (valid.Add(id) && !_published.Contains(id))
        {
            if (Directory.CreateDirectory(SnapshotFolder).LinkTarget != null)
                throw new IOException("Cannot store export snapshots through a linked folder.");
            string temporary = Path.Combine(SnapshotFolder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using var writer = new StreamWriter(file, new UTF8Encoding(false), leaveOpen: true);
                    writer.Write(saved.Snapshot);
                    writer.Flush();
                    file.Flush(true);
                }
                File.Move(temporary, MixPath(id), overwrite: true);
                SnapshotWrites++;
            }
            finally { TryRemove(temporary); }
        }
        return saved with { Snapshot = "", SnapshotId = id };
    }

    private SavedExport ReadSnapshot(SavedExport saved, Dictionary<string, string> loaded)
    {
        if (saved.SnapshotId is not { } id) return saved; // legacy inline snapshots
        try
        {
            if (!ValidId(id)) throw new InvalidDataException("Invalid snapshot ID.");
            if (!loaded.TryGetValue(id, out string? text))
            {
                string path = MixPath(id);
                if (new DirectoryInfo(SnapshotFolder).LinkTarget != null || new FileInfo(path).LinkTarget != null)
                    throw new IOException("Unexpected link in the export snapshots.");
                var bytes = File.ReadAllBytes(path);
                if (Convert.ToHexString(SHA256.HashData(bytes)) != id)
                    throw new InvalidDataException("Mix checksum mismatch.");
                text = Encoding.UTF8.GetString(bytes);
                _ = Mix.FromJson(text);
                loaded.Add(id, text);
                _snapshotIds.GetValue(text, _ => new Digest(id));
                _published.Add(id);
            }
            return saved with { Snapshot = text, SnapshotId = null };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.Json.JsonException or ArgumentException or NullReferenceException)
        {
            return saved with { State = ExportState.Failed, Snapshot = "",
                Error = $"Cannot recover the mix for {Path.GetFileName(saved.Path)}. {ex.Message}" };
        }
    }

    private static void TryRemove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void PruneSnapshots(HashSet<string> live)
    {
        // After a crash a previous writer may have published a snapshot before
        // replacing the journal. Only the lease owner may delete these files.
        try
        {
            var folder = new DirectoryInfo(SnapshotFolder);
            if (!folder.Exists || folder.LinkTarget != null) return;
            foreach (var file in folder.EnumerateFiles())
            {
                if (file.LinkTarget != null) continue;
                string name = Path.GetFileNameWithoutExtension(file.Name);
                if (file.Extension == ".sidmix" && ValidId(name) && !live.Contains(name) ||
                    file.Extension == ".tmp" && Guid.TryParseExact(name, "N", out _))
                    TryRemove(file.FullName);
            }
            if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
