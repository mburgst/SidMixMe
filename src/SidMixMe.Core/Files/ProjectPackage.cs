using System.Security.Cryptography;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Writers.SevenZip;
using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Files;

/// <summary>
/// A mix with everything it needs in one 7z file: the mix itself, which is JSON, a playlist
/// to read, and the tunes in a folder. Unpacked by hand it opens just as well.
/// </summary>
public static partial class ProjectPackage
{
    public const string Ending = ".7z";
    private const string Playlist = "playlist.txt";
    private const int MostFiles = 5000, LargestTune = 1 << 20, LargestMix = 64 << 20;

    public static bool IsPackage(string path) => Path.GetExtension(path).Equals(Ending, StringComparison.OrdinalIgnoreCase);

    public static void Export(string path, Mix mix, string? hvsc) =>
        ExportAsync(path, mix, hvsc).GetAwaiter().GetResult();

    /// <summary>Pass a snapshot if the mix can still be edited. Progress runs on the worker.</summary>
    public static Task ExportAsync(string path, Mix snapshot, string? hvsc, Action<string, double>? progress = null, CancellationToken cancel = default) =>
        Task.Run(() => Write(Path.GetFullPath(path), snapshot, hvsc, progress, cancel), cancel);

    private static async Task Write(string path, Mix mix, string? hvsc, Action<string, double>? progress, CancellationToken cancel)
    {
        progress?.Invoke("Collecting tunes", 0);
        cancel.ThrowIfCancellationRequested();
        Mix copy = Mix.FromJson(mix.ToJson());
        var tunes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var places = new Dictionary<string, (string File, string Md5)>();
        var headers = new Dictionary<string, SidFile>();
        int collected = 0, total = copy.ProjectTunes.Count();
        foreach (Clip clip in copy.ProjectTunes)
        {
            cancel.ThrowIfCancellationRequested();
            if (!places.TryGetValue(clip.File, out (string File, string Md5) place))
            {
                byte[] data;
                try { data = StemService.ReadSid(clip.File); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new FileNotFoundException($"\"{clip.Title}\" cannot be packed: {e.Message}", e); }
                string md5 = Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
                if (MixFile.WithinHvsc(clip.File, hvsc) is { } within)
                {
                    tunes[MixFile.TunesFolder + within] = data;
                    place = (MixFile.Prefix + within, md5);
                }
                else
                {
                    string name = Clean(Path.GetFileNameWithoutExtension(clip.File)), entry = $"{MixFile.OwnFolder}/{name}.sid";
                    for (int i = 2; tunes.TryGetValue(entry, out byte[]? other) && !other.AsSpan().SequenceEqual(data); i++)
                        entry = $"{MixFile.OwnFolder}/{name} {i}.sid";
                    tunes[entry] = data;
                    place = (entry, md5);
                }
                places[clip.File] = place;
                headers[place.File] = SidFile.Parse(data);
                if (tunes.Count > MostFiles - 2)
                    throw new InvalidDataException("There are too many tunes for one package.");
            }
            if (!string.IsNullOrEmpty(clip.Md5) && !clip.Md5.Equals(place.Md5, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The file for \"{clip.Title}\" changed. Repair the project before packing it.");
            (clip.File, clip.Md5) = place;
            if (++collected % Math.Max(1, total / 100) == 0)
                progress?.Invoke("Collecting tunes", 0.25 * collected / total);
        }

        cancel.ThrowIfCancellationRequested();
        string title = Clean(Path.GetFileNameWithoutExtension(path));
        await WriteArchive(path, title + ".sidmix", Encoding.UTF8.GetBytes(copy.ToJson()),
            Encoding.UTF8.GetBytes(Describe(title, copy, headers)), tunes, progress, cancel);
    }

    private static async Task WriteArchive(string path, string manifest, byte[] contents, byte[]? playlist,
        Dictionary<string, byte[]> tunes, Action<string, double>? progress, CancellationToken cancel)
    {
        string temporary = TemporaryPath(Path.GetDirectoryName(path)!);
        // Only a file we have created ourselves may be removed on failure.
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        bool published = false;
        try
        {
            await using (file)
            await using (var writer = new SevenZipWriter(file, new SevenZipWriterOptions(CompressionType.LZMA2)))
            {
                int written = 0;
                async Task Add(string name, byte[] data)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (data.Length > LargestMix)
                        throw new InvalidDataException($"{name} is too large for a package.");
                    using var stream = new MemoryStream(data);
                    await writer.WriteAsync(name, stream, DateTime.Now, cancel);
                    progress?.Invoke("Packing project", 0.25 + 0.7 * ++written / (tunes.Count + 2));
                    cancel.ThrowIfCancellationRequested();
                }
                await Add(manifest, contents);
                if (playlist != null) await Add(Playlist, playlist);
                foreach ((string name, byte[] data) in tunes.OrderBy(t => t.Key, StringComparer.Ordinal))
                    await Add(name, data);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            published = true;
            progress?.Invoke("Packing project", 1);
        }
        finally
        {
            if (!published)
                File.Delete(temporary);
        }
    }

    /// <summary>Unpacks into a new folder beside the package, or in the documents where that cannot be written. Returns the mix.</summary>
    public static string Import(string path) => ImportAsync(path).GetAwaiter().GetResult();

    public static Task<string> ImportAsync(string path, Action<string, double>? progress = null, CancellationToken cancel = default) =>
        Task.Run(() => Unpack(Path.GetFullPath(path), progress, cancel), cancel);

    private static async Task<string> Unpack(string path, Action<string, double>? progress, CancellationToken cancel)
    {
        progress?.Invoke("Reading package", 0);
        cancel.ThrowIfCancellationRequested();
        string name = Clean(Path.GetFileNameWithoutExtension(path));
        string parent = Path.GetDirectoryName(path)!;
        string temporary;
        try { temporary = NewStage(parent); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SidMixMe");
            temporary = NewStage(parent);
        }
        bool published = false;
        try
        {
            string mix = await Extract(path, temporary, progress, cancel);
            // A whole, validated folder appears in a single rename. Never merge with
            // an earlier import, even if another instance is opening the same package.
            for (int i = 1; ; i++)
            {
                cancel.ThrowIfCancellationRequested();
                string folder = Path.Combine(parent, i == 1 ? name : $"{name} ({i})");
                try { Directory.Move(temporary, folder); }
                catch (IOException) when (Directory.Exists(folder) || File.Exists(folder)) { continue; }
                published = true;
                progress?.Invoke("Unpacking project", 1);
                return Path.Combine(folder, mix);
            }
        }
        finally
        {
            if (!published)
                Directory.Delete(temporary, recursive: true);
        }
    }

    /// <summary>Takes what belongs in a package and nothing else: it may come from anybody.</summary>
    private static async Task<string> Extract(string path, string folder, Action<string, double>? progress, CancellationToken cancel,
        bool library = false)
    {
        try
        {
            await using IAsyncArchive archive = await SevenZipArchive.OpenAsyncArchive(path, cancellationToken: cancel);
            var files = new Dictionary<string, IArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            string? mixName = null;
            await foreach (IArchiveEntry entry in archive.EntriesAsync.WithCancellation(cancel))
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.IsDirectory || entry.Key is not { } key)
                    continue;
                string name = key.Replace('\\', '/');
                bool mix = library ? name == SampleManifest : IsMix(name);
                bool tune = name.StartsWith(MixFile.TunesFolder + "/", StringComparison.Ordinal) && name.EndsWith(".sid", StringComparison.OrdinalIgnoreCase)
                    && (!library || IsSampleSource(name));
                if (!mix && !tune && (library || name != Playlist) || name.Split('/').Any(part => part is "" or "." or ".." || part != Clean(part)))
                    continue;
                int most = tune ? LargestTune : LargestMix;
                if (entry.Size < 0 || entry.Size > most)
                    throw new InvalidDataException($"{name} in the package is too large.");
                if (files.Count >= MostFiles)
                    throw new InvalidDataException("There are too many files in the package.");
                if (!files.TryAdd(name, entry))
                    throw new InvalidDataException($"{name} appears twice in the package.");
                if (mix)
                {
                    if (mixName is not null)
                        throw new InvalidDataException($"There is more than one mix in {Path.GetFileName(path)}. Unpack it and open the one you want.");
                    mixName = name;
                }
            }
            if (mixName is null)
                throw new InvalidDataException(library ? "This package has no DJ sample library." : $"There is no mix in {Path.GetFileName(path)}.");

            var buffer = new byte[65536];
            int written = 0;
            foreach ((string name, IArchiveEntry entry) in files)
            {
                cancel.ThrowIfCancellationRequested();
                string target = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using Stream from = await entry.OpenEntryStreamAsync(cancel);
                await using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                for (long left = entry.Size; left > 0;)
                {
                    int count = (int)Math.Min(left, buffer.Length);
                    await from.ReadExactlyAsync(buffer.AsMemory(0, count), cancel);
                    await to.WriteAsync(buffer.AsMemory(0, count), cancel);
                    left -= count;
                }
                progress?.Invoke("Unpacking project", 0.95 * ++written / files.Count);
            }
            cancel.ThrowIfCancellationRequested();
            if (!library) Mix.FromJson(await File.ReadAllTextAsync(Path.Combine(folder, mixName), cancel));
            return mixName;
        }
        catch (Exception e) when (e is SharpCompressException or EndOfStreamException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException or System.Text.Json.JsonException)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is damaged, or no 7z file.", e);
        }
    }

    private static bool IsMix(string name) => !name.Contains('/') && name.EndsWith(".sidmix", StringComparison.OrdinalIgnoreCase);

    private static string TemporaryPath(string parent) => Path.Combine(parent, $".sidmixme-{Guid.NewGuid():N}.tmp");

    private static string NewStage(string parent)
    {
        string folder = TemporaryPath(parent);
        if (Directory.Exists(folder))
            throw new IOException("Cannot create the temporary package folder.");
        return Directory.CreateDirectory(folder).FullName;
    }

    /// <summary>A name that every system takes.</summary>
    private static string Clean(string name)
    {
        string clean = string.Concat(name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        return clean.Length == 0 ? "_" : clean;
    }

    private static string Describe(string title, Mix mix, Dictionary<string, SidFile> headers)
    {
        static string Clock(double seconds) => FormattableString.Invariant($"{(int)seconds / 60}:{(int)seconds % 60:00}");
        var text = new StringBuilder();
        text.AppendLine(title);
        if (mix.Clips.Count > 0)
        {
            int tunes = mix.Decks.Count(), samples = mix.Clips.Count - tunes;
            string inserts = samples == 0 ? "" : $", {samples} samples";
            text.AppendLine($"Timeline  {tunes} tunes{inserts}, {Clock(mix.Clips.Max(MixPlan.EndOf))}");
        }
        else
            text.AppendLine($"Setlist  {mix.Setlist.Count} tunes");
        text.AppendLine("Made with SidMixMe, https://github.com/mburgst/SidMixMe");
        if (mix.Options is { } options)
            text.AppendLine($"{(options.DjMix ? "DJ Mix" : options.MedianTempo ? "Median tempo" : "Gliding tempo")}, {options.Bars} bars, bass swap {(options.SwapBass ? "on" : "off")}, {(options.MostSeconds == 0 ? "whole tunes" : $"up to {Clock(options.MostSeconds)} per tune")}");
        text.AppendLine();
        foreach (Clip clip in mix.Clips.OrderBy(c => c.Start))
        {
            SidFile header = headers[clip.File];
            text.AppendLine($"{Clock(clip.Start),6} - {Clock(MixPlan.EndOf(clip)),-6} {clip.Title}, {header.Author}, {header.Released}");
            string[] facts =
            [
                clip.File.StartsWith(MixFile.Prefix, StringComparison.Ordinal) ? "HVSC " + clip.File[MixFile.Prefix.Length..] : clip.File,
                header.Songs > 1 ? $"song {clip.Song} of {header.Songs}" : "",
                clip.Bpm is double bpm ? FormattableString.Invariant($"{bpm * clip.Speed:F1} BPM") + (Math.Abs(clip.Speed - 1) < 1e-4 ? "" : FormattableString.Invariant($" (originally {bpm:F1})")) : "",
                MusicKey.OfClip(clip) is { } key ? "key " + key : "",
                clip.Sound?.Reduced is { } sound ? $"own chip sound{(sound.Engine == SoundEngine.SidLite ? ", SIDLite" : "")}" : ""
            ];
            text.AppendLine("                " + string.Join(", ", facts.Where(f => f.Length > 0)));
        }
        if (mix.Setlist.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Setlist order");
            int n = 0;
            foreach (Clip listed in mix.Setlist)
            {
                SidFile header = headers[listed.File];
                text.AppendLine($"{++n,3}. {listed.Title}, {header.Author}{(header.Songs > 1 ? $", song {listed.Song}" : "")}");
            }
        }
        return text.ToString().ReplaceLineEndings("\r\n");
    }
}
