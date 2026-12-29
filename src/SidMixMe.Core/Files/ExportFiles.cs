using System.Text;
using SidMixMe.Audio;
using SidMixMe.Mixing;

namespace SidMixMe.Files;

public sealed record AudioTags(string Title, string Artist = "", string Album = "", string Year = "")
{
    internal IEnumerable<(string Id3, string Flac, string Wave, string Value)> Fields()
    {
        yield return ("TIT2", "TITLE", "INAM", Title);
        if (!string.IsNullOrWhiteSpace(Artist)) yield return ("TPE1", "ARTIST", "IART", Artist);
        if (!string.IsNullOrWhiteSpace(Album)) yield return ("TALB", "ALBUM", "IPRD", Album);
        if (!string.IsNullOrWhiteSpace(Year)) yield return ("TYER", "DATE", "ICRD", Year);
    }

    internal void AppendWaveInfo(Stream file)
    {
        using var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        long start = file.Position;
        writer.Write("LIST"u8);
        writer.Write(0);
        writer.Write("INFO"u8);
        foreach (var tag in Fields())
        {
            writer.Write(Encoding.ASCII.GetBytes(tag.Wave));
            byte[] data = Encoding.UTF8.GetBytes(tag.Value + "\0");
            writer.Write(data.Length);
            writer.Write(data);
            if ((data.Length & 1) != 0) writer.Write((byte)0);
        }
        long end = file.Position;
        file.Position = start + 4;
        writer.Write(checked((int)(end - start - 8)));
        file.Position = 4;
        writer.Write(checked((int)(end - 8)));
        file.Position = end;
    }
}

public sealed record AudioExportOptions(AudioTags? Tags = null, bool Cue = false, bool Tracklist = false, bool Separate = false)
{
    public static double EstimatedMiB(Mix mix, string extension, bool separate)
    {
        double seconds = mix.Clips.Count == 0 ? 0 : mix.Clips.Max(MixPlan.EndOf);
        if (separate) seconds += mix.Clips.Sum(c => MixPlan.EndOf(c) - c.Start);
        double bytes = extension.ToLowerInvariant() switch
        {
            ".mp3" => Mp3Encoder.Kilobits * 1000 / 8,
            ".flac" => Player.SampleRate * 6 * 0.6,
            _ => Player.SampleRate * 6
        };
        return seconds * bytes / 1048576;
    }
}

/// <summary>Stage everything on the target volume. Only the main audio file may replace an existing file.</summary>
internal sealed class ExportFiles : IDisposable
{
    private readonly string _folder, _destination, _extension;
    private readonly string? _cue, _list, _tracks;
    public string Main { get; }

    internal ExportFiles(string path, AudioExportOptions options)
    {
        _destination = Path.GetFullPath(path);
        string parent = Path.GetDirectoryName(_destination)!;
        _extension = Path.GetExtension(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        string Extra(string name)
        {
            string target = Path.Combine(parent, name);
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException($"{name} already exists. Choose another name for the mix.");
            return target;
        }
        if (options.Cue) _cue = Extra(stem + ".cue");
        if (options.Tracklist) _list = Extra(stem + ".txt");
        if (options.Separate) _tracks = Extra(stem + " tracks");
        _folder = Path.Combine(parent, $".sidmixme-{Guid.NewGuid():N}");
        if (Directory.Exists(_folder)) throw new IOException("Cannot create the temporary export folder.");
        Directory.CreateDirectory(_folder);
        Main = Path.Combine(_folder, "mix" + _extension);
    }

    internal string Track(int number, string title)
    {
        string safe = string.Concat(title.Take(72).Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        string folder = Path.Combine(_folder, "tracks");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, $"{number:D2} - {safe}{_extension}");
    }

    private static string Line(string input) => input.Replace('\n', ' ').Replace('\r', ' ').Replace('"', '\'').Trim();

    internal static string Chapters(Clip[] order)
    {
        var text = new StringBuilder();
        if (order.Length > 0 && order[0].Start >= 1) text.AppendLine("00:00 Intro");
        foreach (Clip clip in order)
        {
            int seconds = (int)clip.Start;
            string hours = seconds >= 3600 ? $"{seconds / 3600:D2}:" : "";
            string artist = string.IsNullOrWhiteSpace(clip.Author) ? "" : Line(clip.Author) + " - ";
            text.AppendLine($"{hours}{seconds / 60 % 60:D2}:{seconds % 60:D2} {artist}{Line(clip.Title)}");
        }
        return text.ToString();
    }

    internal static string CueSheet(Clip[] order, AudioTags tags, string file)
    {
        if (order.Length > 99) throw new InvalidOperationException("A CUE sheet supports at most 99 tracks. Choose a timestamp list instead.");
        if (Line(file) != file) throw new InvalidOperationException("Use an audio filename without quotes or line breaks for a CUE sheet.");
        string format = Path.GetExtension(file).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? "MP3" : "WAVE";
        var text = new StringBuilder();
        if (tags.Year.Length > 0) text.AppendLine($"REM DATE {Line(tags.Year)}");
        if (tags.Artist.Length > 0) text.AppendLine($"PERFORMER \"{Line(tags.Artist)}\"");
        text.AppendLine($"TITLE \"{Line(tags.Title)}\"");
        text.AppendLine($"FILE \"{file}\" {format}");
        long previous = -1;
        foreach ((int i, Clip clip) in order.Index())
        {
            long frames = (long)Math.Round(clip.Start * 75);
            if (frames <= previous)
                throw new InvalidOperationException("Two tunes start at the same CUE frame. Use a timestamp list instead.");
            previous = frames;
            text.AppendLine($"  TRACK {i + 1:D2} AUDIO");
            text.AppendLine($"    TITLE \"{Line(clip.Title)}\"");
            if (clip.Author.Length > 0) text.AppendLine($"    PERFORMER \"{Line(clip.Author)}\"");
            if (i == 0 && frames > 0) text.AppendLine("    INDEX 00 00:00:00");
            text.AppendLine($"    INDEX 01 {frames / 4500:D2}:{frames / 75 % 60:D2}:{frames % 75:D2}");
        }
        return text.ToString();
    }

    internal void Finish(Clip[] order, AudioTags tags, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string cue = Path.Combine(_folder, "chapters.cue"), list = Path.Combine(_folder, "chapters.txt");
        if (_cue is not null) File.WriteAllText(cue, CueSheet(order, tags, Path.GetFileName(_destination)));
        if (_list is not null) File.WriteAllText(list, Chapters(order));
        bool cueMoved = false, listMoved = false, tracksMoved = false;
        string tracks = Path.Combine(_folder, "tracks");
        try
        {
            if (_cue is not null) { File.Move(cue, _cue); cueMoved = true; }
            if (_list is not null) { File.Move(list, _list); listMoved = true; }
            if (_tracks is not null) { Directory.Move(tracks, _tracks); tracksMoved = true; }
            token.ThrowIfCancellationRequested();
            File.Move(Main, _destination, overwrite: true);
        }
        catch
        {
            if (cueMoved) File.Move(_cue!, cue);
            if (listMoved) File.Move(_list!, list);
            if (tracksMoved) Directory.Move(_tracks!, tracks);
            throw;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
