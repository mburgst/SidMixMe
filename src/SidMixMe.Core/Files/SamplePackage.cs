using System.Text.Json;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Files;

public static partial class ProjectPackage
{
    private const string SampleManifest = "samples.json";
    private sealed record Bookmarks(int Version, LibrarySample[] Samples);
    private static string ArchivePath(string hash) => $"{MixFile.TunesFolder}/{hash.ToLowerInvariant()}.sid";
    private static bool IsSampleSource(string name) =>
        Path.GetFileNameWithoutExtension(name) is { Length: 32 } hash && hash.All(Uri.IsHexDigit) && name == ArchivePath(hash);

    // Bookmarks carry original SID files, never rendered audio or local project paths.
    internal static async Task ExportSamples(string destination, LibrarySample[] samples, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (samples.Length == 0) throw new InvalidDataException("Save a voice first.");
        var tunes = new Dictionary<string, byte[]>();
        var portable = new List<LibrarySample>();
        foreach (var group in samples.GroupBy(e => e.File))
        {
            cancel.ThrowIfCancellationRequested();
            byte[] data = StemService.ReadSid(group.Key);
            var sid = SidFile.Parse(data);
            string hash = MixFile.Md5Of(data);
            string key = ArchivePath(hash);
            tunes[key] = data;
            if (tunes.Count >= MostFiles) throw new InvalidDataException("Too many sources in one library.");
            foreach (var e in group)
            {
                if (!e.Valid || e.Song > sid.Songs || e.Chips != sid.Chips || !hash.Equals(e.Md5, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Repair {e.Name} before exporting.");
                portable.Add(e with { File = key });
            }
        }
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new Bookmarks(1, [.. portable]), Mix.Json);
        await WriteArchive(Path.GetFullPath(destination), SampleManifest, manifest, null, tunes, null, cancel);
    }

    internal static async Task<LibrarySample[]> ImportSamples(string package, string destination, IReadOnlySet<string> existing,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        string stage = NewStage(Path.GetFullPath(destination));
        try
        {
            await Extract(package, stage, null, cancel, library: true);
            Bookmarks? manifest;
            try
            {
                manifest = JsonSerializer.Deserialize<Bookmarks>(
                    await File.ReadAllTextAsync(Path.Combine(stage, SampleManifest), cancel), Mix.Json);
            }
            catch (JsonException ex) { throw new InvalidDataException("Invalid DJ sample library.", ex); }
            if (manifest is not { Version: 1, Samples: { Length: > 0 } })
                throw new InvalidDataException("Empty or unsupported DJ sample library.");

            // Only verified sources referenced by newly added bookmarks leave staging.
            var imported = new List<LibrarySample>();
            var ids = new HashSet<string>();
            foreach (var e in manifest.Samples)
            {
                cancel.ThrowIfCancellationRequested();
                if (e is not { Md5.Length: 32 } || !e.Md5.All(Uri.IsHexDigit) || e.File != ArchivePath(e.Md5) || !ids.Add(e.Id))
                    throw new InvalidDataException("Invalid or repeated DJ sample.");
                var local = e with { File = Path.Combine(stage, e.File) };
                if (!local.Valid) throw new InvalidDataException($"Invalid DJ sample settings for {e.Name}.");
                if (!existing.Contains(e.Id)) imported.Add(local);
            }
            if (imported.Count == 0) return [];

            string ready = Path.Combine(stage, "ready"), published = Path.Combine(destination, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ready);
            foreach (var group in imported.GroupBy(e => e.File))
            {
                cancel.ThrowIfCancellationRequested();
                byte[] data = StemService.ReadSid(group.Key);
                var sid = SidFile.Parse(data);
                string hash = MixFile.Md5Of(data);
                if (group.Any(e => e.Song > sid.Songs || e.Chips != sid.Chips || !hash.Equals(e.Md5, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("A packed SID does not match the sample library.");
                File.Move(group.Key, Path.Combine(ready, Path.GetFileName(group.Key)));
            }
            cancel.ThrowIfCancellationRequested();
            Directory.Move(ready, published);
            return [.. imported.Select(e => e with { File = Path.Combine(published, Path.GetFileName(e.File)) })];
        }
        finally { Directory.Delete(stage, recursive: true); }
    }
}
