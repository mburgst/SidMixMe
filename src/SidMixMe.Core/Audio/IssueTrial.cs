using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal sealed record IssueTarget(string ClipId, int Track, string Label, bool Locked)
{
    internal void Change(Mix mix, double? gain)
    {
        Clip clip = mix.Clips.Single(c => c.Id == ClipId);
        if (Track < 0)
        {
            if (gain.HasValue) clip.Gain *= gain.Value;
            else clip.Mute = true;
        }
        else
        {
            while (clip.Tracks.Count <= Track) clip.Tracks.Add(new());
            if (gain.HasValue) clip.Tracks[Track].Gain *= gain.Value;
            else clip.Tracks[Track].Mute = true;
        }
    }
}

// Compare three copies in the same window and with the full effect history.
// Removing one layer can expose a ducked host. Evaluate that signal as well,
// rather than subtracting one stem from an already limited stereo file.
internal sealed record IssueTrial(IssueTarget Target, double AdjustmentDb, MixRange Range, MixInspection Original,
    MixInspection Muted, MixInspection Proposal, double Before, double Without, double After)
{
    internal bool Improved => Before > 0 && After < Before - 0.01;
    internal bool CanApply(Mix mix) => Improved && !Target.Locked &&
        mix.Clips.Find(c => c.Id == Target.ClipId) is { Locked: false } clip && !Blend.Protected(mix).Contains(clip);

    internal void Apply(Mix mix)
    {
        if (!CanApply(mix)) throw new InvalidOperationException("Recheck this passage before applying a change.");
        Target.Change(mix, Math.Pow(10, AdjustmentDb / 20));
    }
}

internal sealed partial record MixInspection
{
    internal IssueTarget[] Targets(Mix mix, MasterIssue issue)
    {
        var locked = Blend.Protected(mix);
        var targets = new List<IssueTarget>();
        foreach (var plan in Plan.Clips.Where(c =>
            c.Clip.Start < issue.At + Math.Clamp(issue.Duration, 0.1, 3) &&
            c.End + 3 * c.EchoDelay > issue.At - 0.25)
            .OrderByDescending(c => c.Clip.Sample != null).ThenByDescending(c => c.Clip.Start))
        {
            Clip c = plan.Clip;
            if (mix.Clips.Find(x => x.Id == c.Id) is not { } source) continue;
            bool protect = source.Locked || locked.Contains(source);
            var title = string.IsNullOrWhiteSpace(c.Title) ? Path.GetFileName(c.File) : c.Title;
            string label = $"{(protect ? "Locked · " : "")}{(c.Sample != null ? "Insert" : "Tune")} · {title} · lane {c.Lane + 1}";
            targets.Add(new(c.Id, -1, label, protect));
            foreach (var t in plan.Tracks.Where(t => t.Audible && t.FollowsVoices == null && t.Settings.Gain > 0))
            {
                string voice = t.Index % 4 == 3 ? "Samples" : $"V{t.Index / 4 * 3 + t.Index % 4 + 1}";
                targets.Add(new(c.Id, t.Index, $"    {voice} · {label}", protect));
            }
        }
        return [.. targets];
    }

    internal async Task<IssueTrial> Test(Mix source, MasterIssue issue, IssueTarget target, StemService stems,
        CancellationToken token)
    {
        // Keep enough history for the rolling level and bass detectors.
        var range = new MixRange(Math.Max(0, issue.At - 2), Math.Min(Plan.Length, issue.At + 3));
        MixExport.Passage Version(bool unchanged, double? factor)
        {
            token.ThrowIfCancellationRequested();
            var copy = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain };
            if (!unchanged) target.Change(copy, factor);
            return new(copy, range);
        }
        // Consider only the selected problem in this neighbourhood. A
        // change to another event in the passage is not evidence of a fix.
        double Severity(MixInspection result)
        {
            return result.Report.Issues.Where(i => i.Kind == issue.Kind &&
                    i.At <= issue.At + Math.Clamp(issue.Duration, 0.25, 1) &&
                    i.At + i.Duration >= issue.At - 0.25)
                .Select(i => i.Kind switch
                {
                    MasterProblem.Channel => 1 + (i.Magnitude ?? 0) - 20 * Math.Log10(0.88),
                    MasterProblem.Peak => (i.Magnitude ?? 0) - MasterReport.CeilingDb,
                    _ => Math.Abs(i.Magnitude ?? 1)
                }).DefaultIfEmpty().Max();
        }
        double db = issue.Kind switch
        {
            MasterProblem.Limiter => -Math.Clamp(Math.Ceiling(issue.Magnitude ?? 6), 3, 18),
            MasterProblem.Peak => -Math.Clamp(Math.Ceiling((issue.Magnitude ?? 0) + 2), 2, 12),
            MasterProblem.Channel => -3,
            _ => -6
        };
        var results = await MixExport.InspectTogether([Version(true, null), Version(false, null),
            Version(false, Math.Pow(10, db / 20))], stems, null, token).ConfigureAwait(false);
        return new(target, db, range, results[0], results[1], results[2],
            Severity(results[0]), Severity(results[1]), Severity(results[2]));
    }
}
