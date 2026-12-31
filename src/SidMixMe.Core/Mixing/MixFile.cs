using System.Security.Cryptography;
using SidMixMe.Library;

namespace SidMixMe.Mixing;

/// <summary>
/// Mixes on disk. A tune of the High Voltage SID Collection is written as its path within
/// the collection, so a mix opens wherever that lies, also on another computer. With it
/// goes the tune's MD5, by which it is found again when a later release has moved it.
/// In the program a clip always has the full path, unless the collection is not there.
/// </summary>
public static class MixFile
{
    public const string Prefix = "hvsc:";

    /// <summary>Beside a mix from a package: its tunes, those of the collection in the folders they have there.</summary>
    internal const string TunesFolder = "tunes", OwnFolder = TunesFolder + "/own";

    /// <summary>The collection's own folders. By them a full path of another computer is understood too.</summary>
    private static readonly string[] Sections = ["/DEMOS/", "/GAMES/", "/MUSICIANS/"];

    /// <param name="hvsc">The folder of the collection, C64Music, if there is one.</param>
    public static Mix Load(string path, string? hvsc)
    {
        Mix mix = Mix.FromJson(File.ReadAllText(path));
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (Clip clip in mix.ProjectTunes)
        {
            Locate(clip, hvsc, folder);
        }
        return mix;
    }

    public static void Save(string path, Mix mix, string? hvsc)
    {
        Mix copy = Mix.FromJson(mix.ToJson());
        string packed = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, TunesFolder);
        var known = new Dictionary<string, string?>();
        foreach (Clip clip in copy.ProjectTunes)
        {
            // Fingerprint personal files too. Don't accept an unexpected
            // replacement just because the user saved an unrelated edit.
            if (string.IsNullOrEmpty(clip.Md5))
            {
                if (!known.TryGetValue(clip.File, out string? sum))
                    known[clip.File] = sum = Md5Of(clip.File);
                clip.Md5 = sum;
            }
            if ((WithinHvsc(clip.File, hvsc) ?? Below(packed, clip.File)) is not { } within)
                continue;
            clip.File = Prefix + within;
        }
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".sidmixme-{Guid.NewGuid():N}.tmp");
        using FileStream file = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (var writer = new StreamWriter(file)) writer.Write(copy.ToJson());
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            file.Dispose();
            File.Delete(temporary);
        }
    }

    /// <summary>
    /// Gives a clip the full path of its tune, if it has none that leads anywhere. True when that changed something.
    /// </summary>
    /// <param name="folder">Where the mix lies: a package has its tunes there.</param>
    public static bool Locate(Clip clip, string? hvsc, string? folder = null)
    {
        string old = clip.File;
        bool relative = old.StartsWith(Prefix, StringComparison.Ordinal);
        if (!relative && Path.IsPathRooted(old) && File.Exists(old))
            return false;

        string? found = null;
        if ((relative ? old[Prefix.Length..] : SectionPath(old)) is { } within)
        {
            string? there = hvsc is null ? null : FileIn(hvsc, within), packed = folder is null ? null : FileIn(Path.Combine(folder, TunesFolder), within);
            // Another release of the collection may have another version of the tune, or have it elsewhere.
            string? Verified(string? file) => file is not null && (clip.Md5 is null ||
                string.Equals(Md5Of(file), clip.Md5, StringComparison.OrdinalIgnoreCase)) ? file : null;
            found = Verified(there) ?? (hvsc is not null && clip.Md5 is { } md5 ? Verified(MovedTo(hvsc, md5)) : null) ?? Verified(packed);
        }
        if (found is null && folder is not null)
        {
            // Tunes from elsewhere: in a package, or beside a mix with which they were moved.
            string name = Path.GetFileName(old.Replace('\\', '/'));
            foreach (string? file in new[] { FileIn(Path.Combine(folder, OwnFolder), name), FileIn(folder, name) })
                if (file is not null && (clip.Md5 is null || string.Equals(Md5Of(file), clip.Md5, StringComparison.OrdinalIgnoreCase)))
                {
                    found = file;
                    break;
                }
        }
        if (found is null)
            return false;
        clip.File = found;
        return true;
    }

    /// <summary>"/MUSICIANS/H/…" for a tune of the collection, else null.</summary>
    internal static string? WithinHvsc(string file, string? hvsc)
    {
        if (file.StartsWith(Prefix, StringComparison.Ordinal))
            return file[Prefix.Length..];
        if (hvsc is not null && Below(hvsc, file) is { } within)
            return within;
        // It may come from another copy of the collection than the one that is set.
        for (string? folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(SongLengthsIn(folder)))
                return Below(folder, file);
        }
        return null;
    }

    private static string? Below(string folder, string file)
    {
        string within = "/" + Path.GetRelativePath(folder, file).Replace('\\', '/');
        return Sections.Any(s => within.StartsWith(s, StringComparison.Ordinal)) ? within : null;
    }

    private static string? SectionPath(string file)
    {
        string path = file.Replace('\\', '/');
        int at = Sections.Max(s => path.LastIndexOf(s, StringComparison.Ordinal));
        return at < 0 ? null : path[at..];
    }

    /// <summary>A file of the collection; a mix from elsewhere cannot lead out of it.</summary>
    private static string? FileIn(string hvsc, string within)
    {
        if (within.Split('/', '\\').Contains("..") || !within.EndsWith(".sid", StringComparison.OrdinalIgnoreCase))
            return null;
        string file = Path.GetFullPath(Path.Combine(hvsc, within.TrimStart('/', '\\')));
        return Path.GetRelativePath(hvsc, file) is var way && !Path.IsPathRooted(way) && !way.StartsWith("..", StringComparison.Ordinal) && File.Exists(file) ? file : null;
    }

    private static string SongLengthsIn(string hvsc) => Path.Combine(hvsc, "DOCUMENTS", "Songlengths.md5");

    private static string? MovedTo(string hvsc, string md5)
    {
        try
        {
            string database = SongLengthsIn(hvsc);
            return File.Exists(database) && HvscDatabaseIndex.FindSongLengthLine(database, [md5]) is { HvscPath: { } path } ? FileIn(hvsc, path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string Md5Of(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    internal static string? Md5Of(string file)
    {
        try { return File.Exists(file) ? Md5Of(Audio.StemService.ReadSid(file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }
}
