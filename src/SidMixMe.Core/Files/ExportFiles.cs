using System.Text;
using System.Security.Cryptography;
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

[Flags]
public enum AudioFormats { None = 0, Wav = 1, Flac = 2, Mp3 = 4 }

public sealed record AudioExportOptions(AudioTags? Tags = null, bool Cue = false, bool Tracklist = false, bool Separate = false,
    AudioFormats Additional = AudioFormats.None, double? TargetLufs = null, MixRange? Range = null, bool MarkerChapters = false,
    bool Report = false)
{
    public IEnumerable<string> Extensions(string primary)
    {
        yield return primary;
        if (Additional.HasFlag(AudioFormats.Wav) && !primary.Equals(".wav", StringComparison.OrdinalIgnoreCase)) yield return ".wav";
        if (Additional.HasFlag(AudioFormats.Flac) && !primary.Equals(".flac", StringComparison.OrdinalIgnoreCase)) yield return ".flac";
        if (Additional.HasFlag(AudioFormats.Mp3) && !primary.Equals(".mp3", StringComparison.OrdinalIgnoreCase)) yield return ".mp3";
    }

    public double TotalMiB(Mix mix, string primary) => Extensions(primary).Sum(ext => EstimatedMiB(mix, ext, Separate, Range));

    internal bool PackedRecovery(string primary) =>
        Extensions(primary).All(ext => ext.Equals(".wav", StringComparison.OrdinalIgnoreCase));

    internal double RecoveryMiB(Mix mix, string primary) =>
        EstimatedMiB(mix, ".wav", Separate, Range) * (PackedRecovery(primary) ? 1 : 8d / 6);

    public static double? AvailableMiB(string path) => AvailableMiB(path, out _);

    internal static double? AvailableMiB(string path, out string root)
    {
        root = Path.GetPathRoot(path) ?? path;
        try
        {
            string full = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var volume = DriveInfo.GetDrives().Where(d => full.StartsWith(
                Path.TrimEndingDirectorySeparator(d.Name).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison))
                .MaxBy(d => d.Name.Length);
            if (volume is not null) root = volume.Name;
            return volume?.AvailableFreeSpace / 1048576d;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Some network and virtual volumes don't report free space. A failed
            // write is still cleaned up by the same staging protocol.
            return null;
        }
    }

    internal static void RequireSpace(double needed, double? available)
    {
        if (available < needed + 1)
            throw new IOException($"Insufficient disk space. About {needed:N1} MiB required, {available:N1} MiB available.");
    }

    public static double EstimatedMiB(Mix mix, string extension, bool separate, MixRange? range = null)
    {
        double seconds = mix.Clips.Count == 0 ? 0 : mix.Clips.Max(MixPlan.EndOf);
        if (range is not null) seconds = Math.Max(0, Math.Min(seconds, range.To) - range.From);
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

internal sealed record ExportReport(MasterReport Master, double? Target, ExportWindow Window)
{
    // Include relative names only. Report levels refer to the master before
    // encoding, the SHA-256 values to the exact bytes that are published.
    internal byte[] Encode(IReadOnlyDictionary<string, ExportFiles.Stamp> files)
    {
        double gain = Target.HasValue ? Master.GainDb(Target.Value) : 0;
        double? peak = double.IsFinite(Master.TruePeakDb) ? Master.TruePeakDb + gain : null;
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1, Measurement = "Stereo master before encoding, including gain. Null levels indicate no measurable signal.",
            SampleRate = Player.SampleRate, Frames = Window.End - Window.Start, StartFrame = Window.Start,
            IntegratedLufs = Master.Lufs + gain, TruePeakDbtp = peak, GainDb = gain, LimiterReductionDb = Master.ReductionDb,
            Files = files.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new
            {
                Name = p.Key, Bytes = p.Value.Length, Sha256 = p.Value.Digest
            })
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>Stage everything on the target volume. Only the main audio file may replace an existing file.</summary>
internal sealed class ExportFiles : IDisposable
{
    private readonly string _folder, _destination, _extension;
    private readonly string? _cue, _list, _tracks, _report;
    public string Main { get; }
    private readonly List<string> _additional = [];
    private readonly Dictionary<string, Stamp> _kept = [];
    private readonly Action<Dictionary<string, Stamp>>? _ready;
    internal bool NeedTracks => _tracks is not null && !_kept.ContainsKey(_tracks);
    internal string[] Outputs(string first)
    {
        var all = new List<string>();
        if (first != Main || !_kept.ContainsKey(_destination)) all.Add(first);
        foreach (string target in _additional)
            if (first != Main || !_kept.ContainsKey(target))
                all.Add(Path.ChangeExtension(first, Path.GetExtension(target)));
        return [.. all];
    }
    internal readonly record struct Stamp(long Length, DateTime Written, string? Digest = null)
    {
        public static Stamp? Read(string path, bool hash = false, Action? poll = null)
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            return new(file.Length, file.LastWriteTimeUtc, hash ? Convert.ToHexString(Hash(path, poll)) : null);
        }

        private static byte[] Hash(string path, Action? poll)
        {
            using var input = File.OpenRead(path);
            if (poll is null) return SHA256.HashData(input);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Span<byte> block = stackalloc byte[16384];
            while (true)
            {
                poll();
                int count = input.Read(block);
                if (count == 0) return hash.GetHashAndReset();
                hash.AppendData(block[..count]);
            }
        }

        public static Stamp? OfOutput(string path, bool hash = true, Action? poll = null)
        {
            if (!Directory.Exists(path)) return Read(path, hash, poll);
            var folder = new DirectoryInfo(path);
            if (folder.EnumerateDirectories().Any()) return null;
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            foreach (var file in folder.EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (file.LinkTarget is not null) return null;
                total += file.Length;
                if (!hash) continue;
                digest.AppendData(Encoding.UTF8.GetBytes(file.Name + "\0"));
                digest.AppendData(Hash(file.FullName, poll));
            }
            return new(total, folder.LastWriteTimeUtc, hash ? Convert.ToHexString(digest.GetHashAndReset()) : null);
        }

        // Jobs saved before 0.5.9 have only size and mtime.
        internal bool Matches(string path, Action? poll = null) => Matches(OfOutput(path, Digest is not null, poll));
        internal bool Matches(Stamp? actual) => actual is { } stamp && Length == stamp.Length && Written == stamp.Written &&
            (Digest is null || Digest == stamp.Digest);
    }
    private readonly Stamp? _original;
    internal Stamp? Original => _original;

    internal ExportFiles(string path, AudioExportOptions options, IReadOnlyDictionary<string, Stamp>? previous = null,
        Action<Dictionary<string, Stamp>>? ready = null, Action? poll = null)
    {
        _ready = ready;
        _destination = Path.GetFullPath(path);
        _original = Stamp.Read(_destination, hash: true, poll);
        bool Completed(string target)
        {
            if (previous is null || !previous.TryGetValue(target, out Stamp saved)
                || !(target == _destination ? saved.Matches(_original) : saved.Matches(target, poll)))
                return false;
            _kept[target] = saved;
            return true;
        }
        Completed(_destination);
        string parent = Path.GetDirectoryName(_destination)!;
        _extension = Path.GetExtension(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        string Extra(string name)
        {
            string target = Path.Combine(parent, name);
            if ((File.Exists(target) || Directory.Exists(target)) && !Completed(target))
                throw new IOException($"{name} already exists. Choose another name for the mix.");
            return target;
        }
        if (options.Cue) _cue = Extra(stem + ".cue");
        if (options.Tracklist) _list = Extra(stem + ".txt");
        if (options.Report) _report = Extra(stem + ".report.json");
        if (options.Separate) _tracks = Extra(stem + " tracks");
        foreach (string extension in options.Extensions(_extension).Skip(1))
            _additional.Add(Extra(stem + extension));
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

    // Both sidecar formats count from the start of the exported audio. When a
    // range starts within a crossfade the incoming tune labels the first frame.
    internal static Clip[] ChaptersOf(Mix mix, AudioExportOptions options, double length)
    {
        double from = options.Range?.From ?? 0, to = Math.Min(length, options.Range?.To ?? length);
        if (options.MarkerChapters)
        {
            var marks = mix.Markers.Where(m => m.At >= from && m.At < to).OrderBy(m => m.At)
                .Select(m => new Clip { Title = m.Name, Start = m.At - from }).ToList();
            if (marks.Count == 0 || marks[0].Start >= 1)
                marks.Insert(0, new Clip { Title = options.Tags?.Title is { Length: > 0 } title ? title : "Intro" });
            return [.. marks];
        }
        var order = mix.Decks.OrderBy(c => c.Start).ToArray();
        if (options.Range is null) return order;
        var chapters = order.Where(c => c.Start >= from && c.Start < to)
            .Select(c => new Clip { Title = c.Title, Author = c.Author, Start = c.Start - from }).ToList();
        if ((chapters.Count == 0 || chapters[0].Start >= 1.0 / 75) &&
            order.LastOrDefault(c => c.Start < from && MixPlan.EndOf(c) > from) is { } playing)
            chapters.Insert(0, new Clip { Title = playing.Title, Author = playing.Author });
        if (chapters.Count == 0) chapters.Add(new Clip { Title = "Range" });
        return [.. chapters];
    }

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

    internal void Finish(Clip[] order, AudioTags tags, CancellationToken token, Action? wait = null,
        ExportReport? report = null)
    {
        void Checkpoint()
        {
            token.ThrowIfCancellationRequested();
            wait?.Invoke();
            token.ThrowIfCancellationRequested();
        }
        Checkpoint();
        string cue = Path.Combine(_folder, "chapters.cue"), list = Path.Combine(_folder, "chapters.txt");
        var publish = new List<(string Source, string Destination)>();
        if (_cue is not null && !_kept.ContainsKey(_cue))
        {
            File.WriteAllText(cue, CueSheet(order, tags, Path.GetFileName(_destination)));
            publish.Add((cue, _cue));
        }
        if (_list is not null && !_kept.ContainsKey(_list))
        {
            File.WriteAllText(list, Chapters(order));
            publish.Add((list, _list));
        }
        string tracks = Path.Combine(_folder, "tracks");
        if (NeedTracks) publish.Add((tracks, _tracks!));
        foreach (string target in _additional)
            if (!_kept.ContainsKey(target))
                publish.Add((Path.ChangeExtension(Main, Path.GetExtension(target)), target));
        // All encoders are closed. Journal the stamps before the first move.
        // After a crash only exact matches in the final locations count as done.
        if (_ready is not null || _report is not null)
        {
            var outputs = new Dictionary<string, Stamp>(_kept);
            foreach (var (source, target) in publish.Append((Main, _destination)))
                if (!outputs.ContainsKey(target))
                    outputs[target] = Stamp.OfOutput(source, poll: Checkpoint) ?? throw new IOException("An export file is missing.");
            if (_report is not null)
            {
                if (report is null) throw new InvalidOperationException("Missing master measurements.");
                var files = new Dictionary<string, Stamp>();
                foreach (var (target, stamp) in outputs)
                    if (target != _tracks && target != _report) files.Add(Path.GetFileName(target), stamp);
                if (_tracks is not null)
                {
                    string folder = NeedTracks ? tracks : _tracks;
                    foreach (string file in Directory.EnumerateFiles(folder))
                    {
                        Checkpoint();
                        string name = Path.GetFileName(_tracks) + "/" + Path.GetFileName(file);
                        files.Add(name, Stamp.Read(file, hash: true, Checkpoint) ?? throw new IOException("Missing tune file."));
                    }
                }
                byte[] json = report.Encode(files);
                if (_kept.TryGetValue(_report, out var previous))
                {
                    if (previous.Digest != Convert.ToHexString(SHA256.HashData(json)))
                        throw new IOException("The previous report describes different audio. Choose a new filename.");
                }
                else
                {
                    Checkpoint();
                    string temp = Path.Combine(_folder, "report.json");
                    File.WriteAllBytes(temp, json);
                    outputs[_report] = Stamp.Read(temp, hash: true, Checkpoint) ?? throw new IOException("Missing report.");
                    publish.Add((temp, _report));
                }
            }
            _ready?.Invoke(outputs);
        }
        // Keep even the side files private while checking potentially large
        // existing outputs. A pause here must not expose a half-published set.
        Checkpoint();
        if (_kept.Any(p => p.Key != _destination && !p.Value.Matches(p.Key, Checkpoint)) ||
            Stamp.Read(_destination, hash: true, Checkpoint) != _original)
            throw new IOException("The destination changed during export. Choose a new filename.");
        Checkpoint();
        var moved = new List<(string Source, string Destination)>();
        try
        {
            foreach (var (source, target) in publish)
            {
                token.ThrowIfCancellationRequested();
                if (target == _tracks) Directory.Move(source, target);
                else File.Move(source, target);
                moved.Add((source, target));
            }
            if (Stamp.Read(_destination) is { } current ? !current.Matches(_original) : _original.HasValue)
                throw new IOException("The destination changed during export. Choose a new filename.");
            token.ThrowIfCancellationRequested();
            if (!_kept.ContainsKey(_destination)) File.Move(Main, _destination, overwrite: _original.HasValue);
        }
        catch
        {
            foreach (var (source, target) in moved)
                if (target == _tracks) Directory.Move(target, source);
                else File.Move(target, source);
            throw;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
