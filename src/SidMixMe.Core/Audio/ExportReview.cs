using SidMixMe.Files;
using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal enum ReviewArea { Source, Setlist, Transition, Tempo, Marker, Duration, Output, Audio }
internal sealed record ExportFinding(ReviewArea Area, string Message, bool Blocks = false, double? At = null, string? ClipId = null);

/// <summary>Inspect a private snapshot. Only blocking issues stop the export. An
/// unchecked pair, intentional tempo change or break can be accepted as-is.</summary>
internal static class ExportReview
{
    internal static void ValidateFormat(Mix mix, string path, AudioExportOptions options)
    {
        if (options.Separate && options.Range is not null)
            throw new InvalidOperationException("Choose the full mix to export separate tunes.");
        double length = AutoMix.Duration(mix.Clips);
        var window = ExportWindow.Of(length, options.Range);
        if (options.Extensions(Path.GetExtension(path)).Contains(".wav", StringComparer.OrdinalIgnoreCase))
        {
            long frames = window.End - window.Start;
            // Keep space for the INFO block as well as the PCM header. Separate
            // files may have much longer title/artist values than the master.
            int extra = 100;
            if (options.Tags is not null || options.Separate)
            {
                var tags = options.Tags ?? new AudioTags(Path.GetFileNameWithoutExtension(path));
                int Size(string title, string artist) =>
                    checked(100 + (title.Length + artist.Length + tags.Album.Length + tags.Year.Length) * 4);
                extra = Size(tags.Title, tags.Artist);
                if (options.Separate) extra = Math.Max(extra, mix.Clips.Max(c => Size(c.Title, c.Author)));
            }
            if (frames > (int.MaxValue - extra) / 6)
                throw new InvalidOperationException("This mix exceeds the WAV size limit. Choose FLAC or export a shorter range.");
        }
        if (options.Cue)
            _ = ExportFiles.CueSheet(ExportFiles.ChaptersOf(mix, options, length), options.Tags ?? new(""), Path.GetFileName(path));
    }

    internal static IEnumerable<string> Paths(string path, AudioExportOptions options)
    {
        string main = Path.GetFullPath(path);
        yield return main;
        foreach (var ext in options.Extensions(Path.GetExtension(main)).Skip(1))
            yield return Path.ChangeExtension(main, ext);
        if (options.Cue) yield return Path.ChangeExtension(main, ".cue");
        if (options.Tracklist) yield return Path.ChangeExtension(main, ".txt");
        if (options.Report) yield return Path.ChangeExtension(main, ".report.json");
        if (options.Separate)
            yield return Path.Combine(Path.GetDirectoryName(main)!, Path.GetFileNameWithoutExtension(main) + " tracks");
    }

    internal static List<ExportFinding> Inspect(Mix mix, string path, AudioExportOptions options, string[] pending, CancellationToken token)
    {
        List<ExportFinding> findings = [];
        void Block(string message) => findings.Add(new(ReviewArea.Output, message, true));
        try
        {
            ValidateFormat(mix, path, options);
        }
        catch (InvalidOperationException e) { Block(e.Message); }
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var (index, output) in Paths(path, options).Index())
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(output);
            if (pending.Contains(output, comparison)) Block($"Another export already targets {name}.");
            else if (Directory.Exists(output) || index != 0 && File.Exists(output)) Block($"{name} already exists. Choose another filename.");
        }
        double needed = options.TotalMiB(mix, Path.GetExtension(path));
        if (AudioExportOptions.AvailableMiB(path) is { } free && free < needed + 1)
            Block($"About {needed:N1} MiB needed, only {free:N1} MiB available. Change the destination or formats.");

        double length = AutoMix.Duration(mix.Clips);
        if (length <= 0 || options.Range is not null && options.Range.Within(length) is null) return findings;
        var relevant = MixExport.Required(mix, options.Range);
        foreach (var source in ProjectRepair.Inspect(new Mix { Clips = [.. relevant] }, token))
        {
            var clip = relevant.First(c => c.File == source.File && c.Md5 == source.Expected);
            findings.Add(new(ReviewArea.Source, source.Changed ? $"Changed or unreadable SID: {source.Name}" :
                $"Missing SID: {source.Name}", true, clip.Start, clip.Id));
        }
        var pairs = Blend.Transitions(mix);
        var links = SetlistLinks.Of(mix, pairs);
        if (links.NeedsUpdate)
            findings.Add(new(ReviewArea.Setlist, $"{links.Summary}. Audio follows the timeline."));
        double from = options.Range?.From ?? 0, to = options.Range?.To ?? length;
        bool InRange(double at) => at >= from && at < to;
        foreach (var pair in pairs)
        {
            token.ThrowIfCancellationRequested();
            if (pair.To.Start >= to || Math.Max(pair.To.Start, MixPlan.EndOf(pair.From)) < from ||
                TransitionReview.Approved(mix, pair)) continue;
            string reason = pair.HasIssue ? pair.Reason ?? "Check this transition" : "Not checked";
            findings.Add(new(ReviewArea.Transition, $"{pair.From.Title} → {pair.To.Title} · {reason}", false, pair.To.Start, pair.To.Id));
        }
        foreach (var c in relevant)
        {
            token.ThrowIfCancellationRequested();
            var map = new TimeMap(c.Speed, c.Tempo);
            double origin = c.Start - map.ToHeard(c.In);
            double start = Math.Max(from, c.Start), finish = Math.Min(to, MixPlan.EndOf(c));
            if (finish <= start) continue;
            double low = map.ToArranged(start - origin), high = map.ToArranged(finish - origin);
            var worst = c.Tempo.Points.Select(p => p.At).Where(t => t >= low && t <= high).Append(low).Append(high)
                .Select(t => (At: t, Delta: map.TempoAt(t) - 1)).MaxBy(p => Math.Abs(p.Delta));
            if (Math.Abs(worst.Delta) > 0.12 + 1e-8)
                findings.Add(new(ReviewArea.Tempo, $"{c.Title} · {worst.Delta:+0.#%;-0.#%} from original speed",
                    false, Math.Clamp(origin + map.ToHeard(worst.At), start, finish), c.Id));
        }

        HashSet<int> seconds = [];
        foreach (var marker in mix.Markers.OrderBy(m => m.At))
        {
            if (marker.At >= length)
                findings.Add(new(ReviewArea.Marker, $"{marker.Name} is past the end of the mix.", At: marker.At));
            else if (InRange(marker.At) && !seconds.Add((int)(marker.At - from)))
                findings.Add(new(ReviewArea.Marker, $"{marker.Name} shares a chapter second with another marker.", At: marker.At));
        }
        if (options.MarkerChapters && !mix.Markers.Any(m => InRange(m.At)))
            findings.Add(new(ReviewArea.Marker, "No marker in this export. Only the opening chapter will be written.", At: from));
        if (options.Range is null && mix.Options is { TargetSeconds: > 0 } project && Math.Abs(length - project.TargetSeconds) >= 1)
        {
            double difference = length - project.TargetSeconds;
            findings.Add(new(ReviewArea.Duration, $"Mix is {Math.Abs(difference):N1} s {(difference > 0 ? "longer" : "shorter")} than the target."));
        }
        return findings;
    }
}
