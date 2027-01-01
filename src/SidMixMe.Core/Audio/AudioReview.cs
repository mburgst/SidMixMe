using System.Security.Cryptography;
using System.Text;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal enum ReviewDecision { Pending, Checked, Intentional }
internal sealed record ReviewedWarning(string Signal, ReviewDecision Decision);

internal sealed partial class ExportReuse
{
    // Match verified audio, not display names, paths, or translated messages.
    // Later unrelated clips need not reopen this warning. The signal history
    // through the listening window includes echoes, ducking and lookahead.
    internal string WarningSignal(MasterIssue issue)
    {
        long end = (long)Math.Ceiling((issue.At + issue.Duration + 3) * Player.SampleRate);
        var key = FormattableString.Invariant(
            $"audio-review/1/{_machine}/{Prefix(end)}/{issue.Kind}/{issue.At:R}/{issue.Duration:R}/{issue.Magnitude:R}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
}

internal sealed record AudioReview(MasterIssue Issue, string Key, string Signal)
{
    internal static AudioReview For(MixInspection scan, MasterIssue issue) =>
        new(issue, FormattableString.Invariant($"{issue.Kind}/{Math.Round(issue.At * Player.SampleRate)}"),
            scan.Reuse.WarningSignal(issue));

    internal ReviewDecision Status(Mix mix) =>
        mix.ReviewedAudio?.TryGetValue(Key, out var item) == true && item?.Signal == Signal &&
        item.Decision is ReviewDecision.Checked or ReviewDecision.Intentional
            ? item.Decision : ReviewDecision.Pending;

    internal void Decide(Mix mix, ReviewDecision decision)
    {
        if (decision == ReviewDecision.Pending)
        {
            mix.ReviewedAudio?.Remove(Key);
            if (mix.ReviewedAudio?.Count == 0) mix.ReviewedAudio = null;
            return;
        }
        var entries = mix.ReviewedAudio ??= [];
        if (entries.Count >= 4096 && !entries.ContainsKey(Key)) entries.Remove(entries.Keys.First());
        entries[Key] = new(Signal, decision);
    }

    // Long warnings are heard in overlapping windows; do not jump over the
    // middle of a quiet passage on the way to the next warning.
    internal MixRange[] Sections(double length)
    {
        double end = Math.Min(length, Issue.At + Math.Max(0.25, Issue.Duration) + 1.5);
        var result = new List<MixRange>();
        for (double start = Math.Max(0, Issue.At - 1.5); start < end; start += 10)
        {
            result.Add(new(start, Math.Min(end, start + 12)));
            if (start + 12 >= end) break;
        }
        return [.. result];
    }
}
