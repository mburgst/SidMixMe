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
public static class ProjectPackage
{
    public const string Ending = ".7z";
    private const string Playlist = "playlist.txt";
    private const int MostFiles = 5000, LargestTune = 1 << 20, LargestMix = 64 << 20;

    public static bool IsPackage(string path) => Path.GetExtension(path).Equals(Ending, StringComparison.OrdinalIgnoreCase);

    public static void Export(string path, Mix mix, string? hvsc)
    {
        Mix copy = Mix.FromJson(mix.ToJson());
        var tunes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var places = new Dictionary<string, (string File, string Md5)>();
        var headers = new Dictionary<string, SidFile>();
        foreach (Clip clip in copy.Tunes)
        {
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
            }
            (clip.File, clip.Md5) = place;
        }

        string title = Clean(Path.GetFileNameWithoutExtension(path)), temporary = path + ".tmp";
        try
        {
            using (FileStream file = File.Create(temporary))
            using (var writer = new SevenZipWriter(file, new SevenZipWriterOptions(CompressionType.LZMA2)))
            {
                void Add(string name, byte[] data)
                {
                    using var stream = new MemoryStream(data);
                    writer.Write(name, stream, DateTime.Now);
                }
                Add(title + ".sidmix", Encoding.UTF8.GetBytes(copy.ToJson()));
                Add(Playlist, Encoding.UTF8.GetBytes(Describe(title, copy, headers)));
                foreach ((string name, byte[] data) in tunes.OrderBy(t => t.Key, StringComparer.Ordinal))
                    Add(name, data);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Unpacks into a new folder beside the package, or in the documents where that cannot be written. Returns the mix.</summary>
    public static string Import(string path)
    {
        List<(string Name, byte[] Data)> files = Read(path);
        string name = Clean(Path.GetFileNameWithoutExtension(path));
        string beside = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string folder;
        try { folder = NewFolder(beside, name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            folder = NewFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SidMixMe"), name);
        }
        foreach ((string file, byte[] data) in files)
        {
            string target = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, data);
        }
        return Path.Combine(folder, files.First(f => IsMix(f.Name)).Name);
    }

    /// <summary>Takes what belongs in a package and nothing else: it may come from anybody.</summary>
    private static List<(string Name, byte[] Data)> Read(string path)
    {
        var files = new List<(string Name, byte[] Data)>();
        try
        {
            using IArchive archive = SevenZipArchive.OpenArchive(path);
            foreach (IArchiveEntry entry in archive.Entries)
            {
                if (entry.IsDirectory || entry.Key is not { } key || files.Count >= MostFiles)
                    continue;
                string name = key.Replace('\\', '/');
                bool mix = IsMix(name), tune = name.StartsWith(MixFile.TunesFolder + "/", StringComparison.Ordinal) && name.EndsWith(".sid", StringComparison.OrdinalIgnoreCase);
                if (!mix && !tune && name != Playlist || name.Split('/').Any(part => part is "" or "." or ".." || part != Clean(part)))
                    continue;
                int most = tune ? LargestTune : LargestMix;
                if (entry.Size > most)
                    throw new InvalidDataException($"{name} in the package is too large.");
                using Stream from = entry.OpenEntryStream();
                var data = new byte[entry.Size];
                from.ReadExactly(data);
                files.Add((name, data));
            }
        }
        catch (Exception e) when (e is SharpCompressException or EndOfStreamException or IndexOutOfRangeException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is damaged, or no 7z file.", e);
        }
        int mixes = files.Count(f => IsMix(f.Name));
        if (mixes != 1)
            throw new InvalidDataException(mixes == 0 ? $"There is no mix in {Path.GetFileName(path)}." : $"There is more than one mix in {Path.GetFileName(path)}. Unpack it and open the one you want.");
        // Says so before anything is written when it is damaged.
        Mix.FromJson(Encoding.UTF8.GetString(files.First(f => IsMix(f.Name)).Data));
        return files;
    }

    private static bool IsMix(string name) => !name.Contains('/') && name.EndsWith(".sidmix", StringComparison.OrdinalIgnoreCase);

    private static string NewFolder(string parent, string name)
    {
        string folder = Path.Combine(parent, name);
        for (int i = 2; Directory.Exists(folder) || File.Exists(folder); i++)
            folder = Path.Combine(parent, $"{name} ({i})");
        Directory.CreateDirectory(folder);
        return folder;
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
            text.AppendLine($"Timeline  {mix.Clips.Count} tunes, {Clock(mix.Clips.Max(MixPlan.EndOf))}");
        else
            text.AppendLine($"Setlist  {mix.Setlist.Count} tunes");
        text.AppendLine("Made with SidMixMe, https://github.com/mburgst/SidMixMe");
        if (mix.Options is { } options)
            text.AppendLine($"{(options.MedianTempo ? "Median tempo" : "Gliding tempo")}, {options.Bars} bars, bass swap {(options.SwapBass ? "on" : "off")}, {(options.MostSeconds == 0 ? "whole tunes" : $"up to {Clock(options.MostSeconds)} per tune")}");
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
