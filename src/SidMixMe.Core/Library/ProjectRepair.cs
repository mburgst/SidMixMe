using SidMixMe.Audio;
using SidMixMe.Mixing;
using SidMixMe.Sid;

namespace SidMixMe.Library;

/// <summary>An exact content match can move automatically. A name match is only a suggestion.</summary>
internal sealed record RepairCandidate(string File, string Md5, SidFile Header)
{
    internal static RepairCandidate Read(string file)
    {
        byte[] bytes = StemService.ReadSid(file);
        return new(file, MixFile.Md5Of(bytes), SidFile.Parse(bytes));
    }
}

internal sealed record SourceProblem(string File, string? Expected, int[] Songs, bool Changed)
{
    public string Name => Path.GetFileName(File.Replace('\\', '/'));
    public string Folder
    {
        get
        {
            string path = File.Replace('\\', '/');
            int slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path[..slash];
        }
    }
    public List<RepairCandidate> Choices { get; } = [];
    public RepairCandidate? Selection { get; set; }
    public bool Exact(RepairCandidate candidate) => string.Equals(candidate.Md5, Expected, StringComparison.OrdinalIgnoreCase);
    public bool Accepts(RepairCandidate candidate) => Songs.All(n => n >= 0 && n <= candidate.Header.Songs);

    public bool Add(RepairCandidate candidate)
    {
        if (!Accepts(candidate)) return false;
        int previous = Choices.FindIndex(c => c.File == candidate.File);
        if (previous < 0) Choices.Add(candidate);
        else
        {
            if (Selection is { } selected && selected.File == candidate.File && selected.Md5 != candidate.Md5)
                Selection = null;
            Choices[previous] = candidate;
        }
        // Identical files in several folders are interchangeable. Keep the
        // first exact result in library order. Never pick just by the title.
        if (Selection is null && Exact(candidate)) Selection = candidate;
        return true;
    }
}

internal static class ProjectRepair
{
    internal static List<SourceProblem> Inspect(Mix snapshot, CancellationToken token = default)
    {
        List<SourceProblem> broken = [];
        foreach (var group in snapshot.ProjectTunes.GroupBy(c => (c.File, c.Md5)))
        {
            token.ThrowIfCancellationRequested();
            var (file, expected) = group.Key;
            var current = TryRead(file);
            var issue = new SourceProblem(file, expected, [.. group.Select(c => c.Song).Distinct().Order()], File.Exists(file));
            if (current is not null && issue.Add(current) && (expected is null || issue.Exact(current))) continue;
            broken.Add(issue);
        }
        return broken;
    }

    private static RepairCandidate? TryRead(string file)
    {
        try { return File.Exists(file) ? RepairCandidate.Read(file) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return null; }
    }

    /// <summary>One pass per folder, independent of how many tracks are missing.
    /// Search only roots supplied by the user or configured in the library.</summary>
    internal static void Search(List<SourceProblem> issues, IEnumerable<string> roots,
        Action<int>? progress = null, CancellationToken token = default)
    {
        if (issues.Count == 0) return;
        var byHash = issues.Where(i => i.Expected != null).ToLookup(i => i.Expected!, StringComparer.OrdinalIgnoreCase);
        var byName = issues.ToLookup(i => i.Name, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
        };
        foreach (string root in roots)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string file in Directory.EnumerateFiles(root, "*.sid", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (!seen.Add(file)) continue;
                    if ((seen.Count & 255) == 0) progress?.Invoke(seen.Count);
                    string name = Path.GetFileName(file);
                    if (byHash.Count == 0 && !byName.Contains(name)) continue;
                    var candidate = TryRead(file);
                    if (candidate is null) continue;
                    foreach (var issue in byHash[candidate.Md5]) issue.Add(candidate);
                    foreach (var issue in byName[name])
                        if (!issue.Exact(candidate)) issue.Add(candidate);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            // A personal folder often contains every missing file. In that case
            // avoid opening the entire HVSC as well.
            if (issues.All(i => i.Selection is { } selected && i.Exact(selected))) break;
        }
        progress?.Invoke(seen.Count);
    }

    /// <summary>Map the old folder and its subfolders, preserving relative paths.
    /// Changed versions remain suggestions requiring individual confirmation.</summary>
    internal static int MapFolder(IEnumerable<SourceProblem> issues, string oldFolder, string root, CancellationToken token)
    {
        int count = 0;
        oldFolder = oldFolder.Replace('\\', '/').TrimEnd('/');
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var issue in issues)
        {
            token.ThrowIfCancellationRequested();
            string source = issue.File.Replace('\\', '/');
            if (oldFolder.Length == 0 || !source.StartsWith(oldFolder + "/", comparison)) continue;
            string relative = source[(oldFolder.Length + 1)..];
            if (relative.Split('/').Any(s => s is ".." or "." or "" || s.Contains(':'))
                || !relative.EndsWith(".sid", StringComparison.OrdinalIgnoreCase)) continue;
            var candidate = TryRead(Path.GetFullPath(Path.Combine(root, relative)));
            if (candidate is null || !issue.Add(candidate)) continue;
            // Choosing an explicit replacement folder is sufficient for a
            // legacy project that never recorded a fingerprint.
            if (issue.Expected is null || issue.Exact(candidate)) issue.Selection = candidate;
            count++;
        }
        return count;
    }

    /// <summary>Validate the entire batch before touching a single clip. This also
    /// rejects a file replaced while the repair dialog was still open.</summary>
    internal static Action Prepare(IEnumerable<SourceProblem> issues, Mix mix, StemService? stems = null)
    {
        var links = new List<(Clip Clip, RepairCandidate Found)>();
        foreach (var issue in issues)
        {
            if (issue.Selection is not { } choice) continue;
            byte[] data = StemService.ReadSid(choice.File);
            if (!issue.Accepts(choice) || MixFile.Md5Of(data) != choice.Md5)
                throw new InvalidDataException($"The file changed. Check {choice.File} again.");
            stems?.Identify(choice.File, data);
            foreach (var clip in mix.ProjectTunes.Where(c => c.File == issue.File && c.Md5 == issue.Expected))
                links.Add((clip, choice));
        }
        return () =>
        {
            foreach (var (clip, found) in links)
            {
                if (clip.Md5 is not null && !string.Equals(clip.Md5, found.Md5, StringComparison.OrdinalIgnoreCase))
                {
                    // This is a confirmed different file, not just a moved one.
                    // Keep the user's grid and automation, refresh measured facts.
                    clip.Analysis = null;
                    clip.ClearRoles();
                    if (!clip.GridByHand) (clip.Bpm, clip.FirstBeat) = (null, 0);
                    (clip.Key, clip.Tuning) = (null, 0);
                    clip.Author = found.Header.Author;
                    clip.Title = found.Header.Title.Length > 0 ? found.Header.Title : Path.GetFileNameWithoutExtension(found.File);
                    while (clip.Tracks.Count < found.Header.Chips * Clip.TracksPerChip) clip.Tracks.Add(new());
                }
                (clip.File, clip.Md5) = (found.File, found.Md5);
            }
        };
    }
}
