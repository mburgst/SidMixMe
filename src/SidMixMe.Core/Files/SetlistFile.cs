using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using SidMixMe.Mixing;

namespace SidMixMe.Files;

/// <summary>Portable single-list exchange. JSON is a setlist-only SidMixMe project.
/// M3U8 readers can ignore our comments and use the relative paths directly.</summary>
internal static class SetlistFile
{
    private sealed record Info(int Song = 0, int? MaxSeconds = null, bool Pinned = false,
        bool SkipLeveling = false, string? Md5 = null, string? Hvsc = null);
    private const string Data = "#SIDMIXME:", Title = "#PLAYLIST:";

    internal static void Save(string path, NamedSetlist list, string? hvsc)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".json")
        {
            MixFile.Save(path, new Mix { SetlistName = list.Name, Setlist = list.Tunes }, hvsc);
            return;
        }
        bool csv = extension == ".csv";
        if (!csv && extension != ".m3u8") throw new InvalidDataException("Choose .json, .csv or .m3u8.");
        string temporary = Path.Combine(folder, $".setlist-{Guid.NewGuid():N}.tmp");
        static string Field(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        static string Label(string value) => Field(value.TrimStart() is [ '=' or '+' or '-' or '@', ..] ? "'" + value : value);
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(csv)))
            {
                if (csv) writer.WriteLine("File,Song,Title,Author,MaxSeconds,Pinned,SkipLeveling,Md5");
                else
                {
                    writer.WriteLine("#EXTM3U");
                    writer.WriteLine(Title + list.Name);
                }
                foreach (var clip in list.Tunes)
                {
                    var within = MixFile.WithinHvsc(clip.File, hvsc);
                    var portable = within == null ? null : MixFile.Prefix + within;
                    string? hash = clip.Md5 ?? MixFile.Md5Of(clip.File);
                    if (csv)
                    {
                        writer.WriteLine($"{Field(portable ?? clip.File)},{clip.Song},{Label(clip.Title)},{Label(clip.Author)},{clip.MaxSeconds},{clip.Pinned},{clip.SkipLeveling},{hash}");
                        continue;
                    }
                    string name = clip.File.StartsWith(MixFile.Prefix, StringComparison.Ordinal)
                        ? clip.File : Path.GetRelativePath(folder, clip.File).Replace(Path.DirectorySeparatorChar, '/');
                    if (name.Contains('\n') || name.Contains('\r'))
                        throw new InvalidDataException("This filename contains a line break. Use JSON or CSV.");
                    writer.WriteLine("#EXTINF:-1," + clip.Title.ReplaceLineEndings(" "));
                    writer.WriteLine(Data + JsonSerializer.Serialize(new Info(clip.Song, clip.MaxSeconds, clip.Pinned,
                        clip.SkipLeveling, hash, portable)));
                    writer.WriteLine(name.StartsWith('#') ? "./" + name : name);
                }
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static NamedSetlist Load(string path, string? hvsc, Func<string, int, Clip> read, CancellationToken token = default)
    {
        if (new FileInfo(path).Length > 64L << 20) throw new InvalidDataException("The setlist exceeds 64 MiB.");
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string title = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        List<Clip> items = [];
        token.ThrowIfCancellationRequested();
        if (extension == ".json")
        {
            var mix = MixFile.Load(path, hvsc);
            if (mix.Clips.Count != 0 || mix.Variants != null || mix.OtherSetlists != null)
                throw new InvalidDataException("Please open full projects via Open. Choose a single exported setlist here.");
            foreach (var c in mix.Setlist)
            {
                token.ThrowIfCancellationRequested();
                RequireSid(c.File);
                if (c.Song is < 1 or > 256 || c.Sample != null)
                    throw new InvalidDataException("Invalid setlist entry.");
                items.Add(Mix.NewEntry(c));
            }
            return new(mix.SetlistName ?? title, items);
        }

        static void RequireSid(string file)
        {
            if (!file.EndsWith(".sid", StringComparison.OrdinalIgnoreCase) || file.Contains('\0'))
                throw new InvalidDataException("Each entry must refer to a local .sid file.");
        }
        void Add(string name, Info info)
        {
            token.ThrowIfCancellationRequested();
            if (info.Song is < 0 or > 256 || info.MaxSeconds is < 0 or > 3600 ||
                info.Md5 is { } hash && (hash.Length != 32 || !hash.All(Uri.IsHexDigit)))
                throw new InvalidDataException($"Invalid settings for entry {items.Count + 1}.");
            RequireSid(name);
            if (name.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(name, UriKind.Absolute, out var uri) && uri.IsFile) name = uri.LocalPath;
            if (!name.StartsWith(MixFile.Prefix, StringComparison.Ordinal))
            {
                if (name.Contains("://")) throw new InvalidDataException("Remote URLs are not supported.");
                name = Path.GetFullPath(name.Replace('\\', Path.DirectorySeparatorChar), folder);
            }
            var link = new Clip { File = info.Hvsc ?? name, Md5 = info.Md5 };
            if (info.Hvsc != null && !info.Hvsc.StartsWith(MixFile.Prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Invalid HVSC location.");
            if (!MixFile.Locate(link, hvsc, folder) && info.Hvsc != null)
                link.File = name;
            var clip = read(link.File, info.Song);
            if (info.Md5 != null && !info.Md5.Equals(clip.Md5, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The SID has changed at entry {items.Count + 1}.");
            if (info.Song > 0 && clip.Song != info.Song)
                throw new InvalidDataException($"Subtune #{info.Song} is missing from {name}.");
            clip.MaxSeconds = info.MaxSeconds;
            clip.Pinned = info.Pinned;
            clip.SkipLeveling = info.SkipLeveling;
            items.Add(clip);
        }

        var utf8 = new UTF8Encoding(false, true);
        if (extension == ".m3u8")
        {
            Info? info = null;
            foreach (string line in File.ReadLines(path, utf8))
            {
                token.ThrowIfCancellationRequested();
                if (line.StartsWith(Title, StringComparison.Ordinal)) title = line[Title.Length..].Trim();
                else if (line.StartsWith(Data, StringComparison.Ordinal))
                    info = JsonSerializer.Deserialize<Info>(line[Data.Length..]) ?? throw new InvalidDataException("Invalid SID comment.");
                else if (!line.StartsWith('#') && !string.IsNullOrWhiteSpace(line))
                {
                    Add(line, info ?? new());
                    info = null;
                }
            }
            if (info != null) throw new InvalidDataException("Missing SID path after a SidMixMe comment.");
        }
        else if (extension == ".csv")
        {
            using var parser = new TextFieldParser(path, utf8) { TrimWhiteSpace = false };
            parser.SetDelimiters(",");
            try
            {
                string[] header = parser.ReadFields() ?? [];
                int Find(string key) => Array.FindIndex(header, h => h.Trim().Equals(key, StringComparison.OrdinalIgnoreCase));
                if (Find("File") == -1) throw new InvalidDataException("The CSV header must include File. Song is optional.");
                while (!parser.EndOfData)
                {
                    var row = parser.ReadFields();
                    if (row == null) break;
                    if (row.Length != header.Length) throw new InvalidDataException("A CSV row has the wrong number of columns.");
                    string? Get(string key)
                    {
                        int i = Find(key);
                        return i >= 0 && row[i].Length > 0 ? row[i] : null;
                    }
                    int? Number(string key) => Get(key) is { } n ? int.Parse(n, CultureInfo.InvariantCulture) : null;
                    bool Flag(string key) => Get(key) is { } v && bool.Parse(v);
                    Add(Get("File") ?? "", new(Number("Song") ?? 0, Number("MaxSeconds"), Flag("Pinned"), Flag("SkipLeveling"), Get("Md5")));
                }
            }
            catch (Exception ex) when (ex is MalformedLineException or FormatException or OverflowException)
            { throw new InvalidDataException($"Check the CSV fields near row {items.Count + 2}.", ex); }
        }
        else throw new InvalidDataException("Choose .json, .csv or .m3u8.");
        if (items.Count == 0) throw new InvalidDataException("No SID files were found in this list.");
        return new(title, items);
    }
}
