using SidMixMe.Library;

namespace SidMixMe.Mixing;

/// <summary>Identify the sounding fragment rather than its editable name or
/// project clip ID. Occurrences in saved variants count separately.</summary>
internal sealed class SampleUsage
{
    private readonly record struct Key(string Source, int Song, int Voice, double From, double Period)
    {
        internal static Key Of(string source, int song, int voice, double from, double period) =>
            new(source, song, voice, Math.Round(from, 6), Math.Round(period, 6));
    }

    private readonly Dictionary<Key, Dictionary<string, int>> _projects = [];
    internal int Unreadable { get; private set; }

    internal Dictionary<string, int>? Projects(LibrarySample e) =>
        _projects.GetValueOrDefault(Key.Of(e.Md5.ToLowerInvariant(), e.Song, e.Voice, e.From, e.Period)) ??
        _projects.GetValueOrDefault(Key.Of(e.File, e.Song, e.Voice, e.From, e.Period));

    internal int Count(LibrarySample e) => Projects(e)?.Values.Sum() ?? 0;

    private void Add(string project, IEnumerable<Clip> samples)
    {
        foreach (var clip in samples)
        {
            if (clip.Sample == null) continue;
            var (voice, period, _) = DjMix.SampleInfo(clip);
            if (voice <= 0) continue;
            var key = Key.Of(clip.Md5?.ToLowerInvariant() ?? clip.File, clip.Song, voice, clip.In, period);
            if (!_projects.TryGetValue(key, out var projects)) _projects[key] = projects = new(ContentIndex.Paths);
            projects[project] = projects.GetValueOrDefault(project) + 1;
        }
    }

    internal static SampleUsage Read(Clip[] current, string? currentPath, IEnumerable<string> recent,
        string? folder, CancellationToken token)
    {
        var result = new SampleUsage();
        result.Add(currentPath ?? "Current mix", current);
        var visited = new HashSet<string>(ContentIndex.Paths);
        if (currentPath != null) visited.Add(currentPath);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
        };
        var files = folder == null ? recent : recent.Concat(Directory.EnumerateFiles(folder, "*.sidmix", options));
        foreach (string path in files)
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(path) || !path.EndsWith(".sidmix", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (new FileInfo(path).Length > 64 << 20) { result.Unreadable++; continue; }
                // Read metadata only. Never follow SID paths declared by an arbitrary project.
                var mix = Mix.FromJson(File.ReadAllText(path));
                result.Add(path, mix.ProjectTunes);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or
                UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException)
            { result.Unreadable++; }
        }
        return result;
    }
}
