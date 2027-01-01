using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal sealed record IssueTarget(string ClipId, int Track, string Label, bool Locked)
{
    internal void Change(Mix mix, double? gain, LevelCut? local = null)
    {
        Clip clip = mix.Clips.Single(c => c.Id == ClipId);
        if (gain.HasValue && local.HasValue)
        {
            clip.LevelCuts = [.. clip.LevelCuts ?? [], local.Value with { Gain = gain.Value }];
            return;
        }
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
    MixInspection Muted, MixInspection Proposal, double Before, double Without, double After, LevelCut? Cut,
    bool Safe, int Attempts)
{
    internal bool Local => Cut.HasValue;
    internal bool Improved => Safe && Before > 0 && (After == 0 || After < Before - 0.01);
    // The analysis always covers the complete warning and neighbours.
    // Audition long passages in bounded overlapping loops.
    internal int Segments => Math.Max(1, (int)Math.Ceiling((Range.To - Range.From - 2) / 10));
    internal MixRange Audition(int segment)
    {
        double from = Range.From + Math.Clamp(segment, 0, Segments - 1) * 10;
        return new(from, Math.Min(Range.To, from + 12));
    }
    internal bool CanApply(Mix mix) => Improved && !Target.Locked &&
        mix.Clips.Find(c => c.Id == Target.ClipId) is { Locked: false } clip && !Blend.Protected(mix).Contains(clip);

    internal void Apply(Mix mix)
    {
        if (!CanApply(mix)) throw new InvalidOperationException("Recheck this passage before applying a change.");
        Target.Change(mix, Math.Pow(10, AdjustmentDb / 20), Cut);
    }
}

internal sealed partial record MixInspection
{
    internal IssueTarget[] Targets(Mix mix, MasterIssue issue)
    {
        var locked = Blend.Protected(mix);
        var targets = new List<IssueTarget>();
        foreach (var plan in Plan.Clips.Where(c =>
            c.Clip.Start < issue.At + Math.Max(issue.Duration, 0.1) &&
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

    private static double Weight(MasterIssue i) => i.Kind switch
    {
        MasterProblem.Channel => 1 + (i.Magnitude ?? 0) - 20 * Math.Log10(0.88),
        MasterProblem.Peak => (i.Magnitude ?? 0) - MasterReport.CeilingDb,
        _ => Math.Abs(i.Magnitude ?? 1)
    };

    internal static bool NoNewWarnings(MasterReport previous, MasterReport proposed)
    {
        // Only the highest true peak is reported. Its position can change
        // after an adjustment, so compare its absolute maximum separately.
        foreach (var item in proposed.Issues)
        {
            if (item.Kind == MasterProblem.Peak)
            {
                if (previous.TruePeakDb <= MasterReport.CeilingDb ||
                    proposed.TruePeakDb > previous.TruePeakDb + 0.01) return false;
                continue;
            }
            if (!previous.Issues.Any(old => old.Kind == item.Kind &&
                old.At - 0.1 <= item.At && item.At + item.Duration <= old.At + old.Duration + 0.1 &&
                Weight(item) <= Weight(old) + 0.01))
                return false;
        }
        return true;
    }

    private LevelCut LocalCut(MasterIssue issue, IssueTarget target)
    {
        var plan = Plan.Clips.Single(p => p.Clip.Id == target.ClipId);
        // A long warning can start well before this particular source.
        // Avoid extrapolating a steep tempo curve into negative song time.
        double Position(double at) => at < plan.Clip.Start
            ? plan.Clip.In + (at - plan.Clip.Start) * plan.Time.TempoAt(plan.Clip.In)
            : plan.Time.ToArranged(plan.HeardIn + at - plan.Clip.Start);
        // Keep the entire detected interval inside the plateau. Include
        // a little extra time for lookahead and intersample peaks.
        double start = issue.At - 0.02;
        double end = issue.At + Math.Max(0.02, issue.Duration) + 0.02;
        return new(target.Track, Position(start - 0.1), Position(start), Position(end), Position(end + 0.1), 1);
    }

    internal Task<IssueTrial> Test(Mix source, MasterIssue issue, IssueTarget target, StemService stems,
        CancellationToken token, bool local = false, IProgress<double>? progress = null) => Task.Run(async () =>
    {
        // Include the longest echo tail, the beginning of a level change
        // and the rolling detectors before and after the entire warning.
        double from = Math.Max(0, Math.Floor((issue.At - 3) * 10) / 10);
        var range = new MixRange(from, Math.Min(Plan.Length, issue.At + issue.Duration + 3));
        LevelCut? cut = local ? LocalCut(issue, target) : null;
        var mix = new Mix { Clips = [.. source.Clips.Select(c => c.Copy())], Gain = source.Gain };
        int index = mix.Clips.FindIndex(c => c.Id == target.ClipId);
        var saved = mix.Clips[index];

        // Verify files once, and keep the exact stems for the entire search.
        // Build every plan from unprocessed settings so muting an insert
        // restores a ducked host and repeated trials never multiply gains.
        var required = MixExport.Required(mix, range).ToHashSet();
        int[] slots = [.. mix.Clips.Index().Where(p => required.Contains(p.Item)).Select(p => p.Index)];
        Dictionary<string, string> sources = [];
        var sounds = await stems.FinalSounds([.. slots.Select(i => mix.Clips[i])], null, token,
            ids => sources = ids).ConfigureAwait(false);
        bool solo = mix.Clips.Any(c => c.Solo);
        long anchor = ExportWindow.Of(Plan.Length, range).Start;
        MixInspection Probe(double? db, MixInspection? original = null)
        {
            token.ThrowIfCancellationRequested();
            mix.Clips[index] = saved.Copy();
            if (db != 0) target.Change(mix, db.HasValue ? Math.Pow(10, db.Value / 20) : null, cut);
            var reuse = new ExportReuse(stems, mix.Gain,
                [.. slots.Index().Select(p => (Clip: mix.Clips[p.Item], sounds[p.Index].ArrangedKey))
                    .Where(p => !p.Clip.Mute && (!solo || p.Clip.Solo))], sources);
            int next = 0;
            var plan = MixPlan.Create(mix, c => next < slots.Length && mix.Clips[slots[next]] == c
                ? sounds[next++] : new ClipSound(null, true, true, 1, null));
            if (local && original != null) reuse.SeedLevelTrial(original.Reuse, anchor);
            var report = MasterCheck.Measure(plan, null, token, range, reuse, store: db == 0);
            return new(plan, report, reuse);
        }
        double Severity(MixInspection result) => result.Report.Issues.Where(i => i.Kind == issue.Kind &&
                i.At <= issue.At + Math.Max(issue.Duration, 0.25) && i.At + i.Duration >= issue.At - 0.25)
            .Select(Weight).DefaultIfEmpty().Max();

        var current = Probe(0);
        var muted = Probe(null);
        double before = Severity(current);
        double without = Severity(muted);
        // Cancellation, ducking and phase changes can be non-monotonic.
        // Try in ascending order, so no smaller effective cut is skipped.
        IssueTrial? best = null;
        int tried = 0;
        for (int step = 1; step <= 48; step++)
        {
            double db = -step * 0.5;
            progress?.Report(db);
            var proposal = Probe(db, current);
            double after = Severity(proposal);
            var attempt = new IssueTrial(target, db, range, current, muted, proposal, before, without, after,
                cut, NoNewWarnings(current.Report, proposal.Report), step);
            tried = step;
            if (attempt.Improved && after == 0) return attempt;
            if (best == null || attempt.Improved && (!best.Improved || after < best.After)) best = attempt;
            if (before == 0 || issue.Kind == MasterProblem.Silence) break;
        }
        return best! with { Attempts = tried };
    }, token);
}
