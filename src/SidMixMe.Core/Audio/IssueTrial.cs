using System.Runtime.CompilerServices;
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
    internal bool Cached { get; init; }
    internal bool EchoSource { get; init; }
    internal long SharedFrames { get; init; }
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

internal sealed partial class ExportReuse
{
    internal string TrialKey(long end) => PointKey(end);
}

internal sealed partial record MixInspection
{
    // Keep reports only. A revisit gets fresh source verification and new
    // audition plans, never a set of retained PCM buffers from a prior job.
    private sealed record Answer(string Identity, MasterIssue Issue, IssueTarget Target, int Ordinal, LevelCut? Cut,
        MixRange Range, double Db, int Attempts, MasterReport Original, MasterReport Muted, MasterReport Proposal);
    private static readonly ConditionalWeakTable<MixInspection, List<Answer>> RecentTrials = new();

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

    private LevelCut LocalCut(MasterIssue issue, IssueTarget target, out double rampStart, out bool echoSource)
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
        echoSource = false;
        if (issue.At >= plan.End && plan.EchoDelay > 0)
        {
            // AddTap reads the processed source again at each rounded delay.
            // Cover only the span feeding the audible repeats, including the
            // original passage in the safety check and audition.
            double delay = Math.Round(plan.EchoDelay * Player.SampleRate) / Player.SampleRate;
            double first = plan.End, last = plan.Clip.Start;
            for (int tap = 1; tap <= 3; tap++)
            {
                double a = Math.Max(Math.Max(plan.Clip.Start, plan.EchoFrom), start - tap * delay);
                double b = Math.Min(plan.End, end - tap * delay);
                if (a >= b) continue;
                first = Math.Min(first, a);
                last = Math.Max(last, b);
            }
            if (first < last)
            {
                start = first;
                end = last;
                echoSource = true;
            }
        }
        rampStart = start - 0.1;
        return new(target.Track, Position(rampStart), Position(start), Position(end), Position(end + 0.1), 1);
    }

    internal Task<IssueTrial> Test(Mix source, MasterIssue issue, IssueTarget target, StemService stems,
        CancellationToken token, bool local = false, IProgress<double>? progress = null,
        bool optimize = true) => Task.Run(async () =>
    {
        // Include the longest echo tail, the beginning of a level change
        // and the rolling detectors before and after the entire warning.
        double from = Math.Max(0, Math.Floor((issue.At - 3) * 10) / 10);
        var range = new MixRange(from, Math.Min(Plan.Length, issue.At + issue.Duration + 3));
        double rampStart = 0;
        bool echoSource = false;
        LevelCut? cut = local ? LocalCut(issue, target, out rampStart, out echoSource) : null;
        var mix = new Mix { Clips = [.. source.Clips], Gain = source.Gain };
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
        var window = ExportWindow.Of(Plan.Length, range);
        var prefix = optimize && local ? new LevelTrialPrefix(window.Start, rampStart) : null;
        MixPlan Build(double? db)
        {
            token.ThrowIfCancellationRequested();
            // The input is a private snapshot. Only the target needs a new
            // settings copy. MixPlan builds its own envelopes for ducking.
            mix.Clips[index] = db == 0 ? saved : saved.Copy();
            if (db != 0) target.Change(mix, db.HasValue ? Math.Pow(10, db.Value / 20) : null, cut);
            int next = 0;
            return MixPlan.Create(mix, c => next < slots.Length && mix.Clips[slots[next]] == c
                ? sounds[next++] : new ClipSound(null, true, true, 1, null));
        }
        ExportReuse Inputs() => new(stems, mix.Gain,
            [.. slots.Index().Select(p => (Clip: mix.Clips[p.Item], sounds[p.Index].ArrangedKey))
                .Where(p => !p.Clip.Mute && (!solo || p.Clip.Solo))], sources);
        var input = Inputs();
        string identity = input.TrialKey(window.RenderEnd(Plan.Length));
        var answers = RecentTrials.GetOrCreateValue(this);
        Answer? cached = null;
        if (optimize)
            lock (answers) cached = answers.Find(a => a.Identity == identity && a.Issue == issue &&
                a.Target == target && a.Ordinal == index && a.Cut == cut && a.Range == range);
        MixInspection Probe(double? db, MixInspection? original = null, MasterReport? known = null)
        {
            var plan = Build(db);
            var reuse = db == 0 ? input : Inputs();
            if (local && original != null) reuse.SeedLevelTrial(original.Reuse, window.Start);
            var report = known ?? MasterCheck.Measure(plan, null, token, range, reuse, store: db == 0,
                trial: db == 0 ? prefix : null);
            return new(plan, report, reuse);
        }
        double Severity(MasterReport result) => result.Issues.Where(i => i.Kind == issue.Kind &&
                i.At <= issue.At + Math.Max(issue.Duration, 0.25) && i.At + i.Duration >= issue.At - 0.25)
            .Select(Weight).DefaultIfEmpty().Max();

        var current = Probe(0, known: cached?.Original);
        var muted = Probe(null, known: cached?.Muted);
        double before = Severity(current.Report), without = Severity(muted.Report);
        IssueTrial Result(double db, MixInspection proposal, int attempts) =>
            new(target, db, range, current, muted, proposal, before, without, Severity(proposal.Report),
                cut, NoNewWarnings(current.Report, proposal.Report), attempts) { EchoSource = echoSource };
        if (cached != null)
            return Result(cached.Db, Probe(cached.Db, current, cached.Proposal), cached.Attempts) with { Cached = true };

        // Local cuts never change the sample routing or the ducked host.
        // Use a private scratch plan and publish only a freshly built winner.
        // Whole-clip gain can affect the host, so those trials rebuild it.
        var scratch = prefix is { Ready: true } ? Build(-0.5) : null;
        var envelope = scratch?.Clips.Single(p => p.Clip.Id == target.ClipId).Clip.LevelCuts;
        IssueTrial? best = null;
        int tried = 0;
        // Phase cancellation and ducking need not be monotonic. Evaluate
        // every smaller step before accepting a complete correction.
        for (int step = 1; step <= 48; step++)
        {
            token.ThrowIfCancellationRequested();
            double db = -step * 0.5;
            progress?.Report(db);
            MixInspection proposal;
            if (scratch != null && envelope != null)
            {
                envelope[^1] = envelope[^1] with { Gain = Math.Pow(10, db / 20) };
                var report = MasterCheck.Measure(scratch, null, token, range, input, store: false, trial: prefix);
                proposal = current with { Report = report };
            }
            else proposal = Probe(db, current);
            var attempt = Result(db, proposal, step);
            tried = step;
            if (best == null || attempt.Improved && (!best.Improved || attempt.After < best.After)) best = attempt;
            if (attempt.Improved && attempt.After == 0 || before == 0 || issue.Kind == MasterProblem.Silence) break;
        }
        var winner = best! with { Attempts = tried, SharedFrames = prefix?.SharedFrames ?? 0 };
        if (scratch != null) winner = winner with { Proposal = Probe(winner.AdjustmentDb, current, winner.Proposal.Report) };
        token.ThrowIfCancellationRequested();
        if (optimize && current.Report.Issues.Count + muted.Report.Issues.Count + winner.Proposal.Report.Issues.Count <= 1024)
        {
            lock (answers)
            {
                if (answers.Count >= 4) answers.RemoveAt(0);
                answers.Add(new(identity, issue, target, index, cut, range, winner.AdjustmentDb, tried,
                    current.Report, muted.Report, winner.Proposal.Report));
            }
        }
        return winner;
    }, token);
}
