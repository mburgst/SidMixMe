using SidMixMe.Files;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal sealed record ExportDemand(string Path, double Size, double Scratch, double Work)
{
    internal static ExportDemand Of(SavedExport saved, Mix mix)
    {
        var options = saved.Options;
        string path = saved.Path, format = System.IO.Path.GetExtension(path);
        // Keep admission cheap on the UI thread. Only estimate space here.
        // ExportFiles rechecks full hashes before reusing any published file.
        bool Present(string target)
        {
            if (saved.Outputs is not { } known || !known.TryGetValue(target, out var stamp)) return false;
            try { return (stamp with { Digest = null }).Matches(target); }
            catch (UnauthorizedAccessException) { return false; }
        }

        bool tracks = options.Separate && !Present(path[..^format.Length] + " tracks");
        double size = 0;
        bool main = false;
        foreach (string ext in options.Extensions(format))
        {
            double audio = AudioExportOptions.EstimatedMiB(mix, ext, false, options.Range);
            if (tracks) size += AudioExportOptions.EstimatedMiB(mix, ext, true) - audio;
            if (Present(System.IO.Path.ChangeExtension(path, ext))) continue;
            main = true;
            size += audio;
        }
        double length = AutoMix.Duration(mix.Clips);
        if (options.Range is { } range) length = Math.Max(0, Math.Min(range.To, length) - range.From);
        double render = (main ? length : 0) + (tracks ? mix.Clips.Sum(c => MixPlan.EndOf(c) - c.Start) : 0);
        double measure = options.TargetLufs.HasValue ? render : 0;
        if (options.Report && (!options.TargetLufs.HasValue || !main)) measure += length;
        double scratch = render * Player.SampleRate * (options.PackedRecovery(format) ? 6 : 8) / 1048576;
        return new(path, size, scratch, render + measure);
    }
}

internal sealed partial class AudioExportQueue
{
    internal delegate double? SpaceProbe(string path, out string root);
    internal SpaceProbe Available { get; init; } = AudioExportOptions.AvailableMiB;

    // _journal guards both admission and the capacity reserved by earlier batches.
    private void EnsureSpace(IEnumerable<AudioExportJob> jobs)
    {
        List<string> issues = [];
        // Restored jobs sharing a snapshot can share the parse as well. Keep
        // only one decoded mix live per group, never in the journal afterwards.
        List<ExportDemand> demands = [];
        foreach (var group in jobs.GroupBy(j => j.Snapshot, ReferenceEqualityComparer.Instance))
        {
            Mix mix = group.First().ReadMix();
            foreach (var job in group) demands.Add(job.Measure(mix));
        }
        CheckSpace(demands, issues);
        if (issues.Count > 0) throw new IOException(issues[0]);
    }

    private string[] CheckSpace(IEnumerable<ExportDemand> pending, List<string> issues)
    {
        var volumes = new Dictionary<string, (double Added, double Held, double Scratch, double? Free)>();
        double scratch = 0;
        void Collect(IEnumerable<ExportDemand> demands, bool queued)
        {
            foreach (var group in demands.GroupBy(item => Path.GetDirectoryName(item.Path)!))
            {
                if (!queued && !Directory.Exists(group.Key)) issues.Add($"Folder unavailable: {group.Key}");
                double? free = Available(group.First().Path, out string root);
                var value = volumes.GetValueOrDefault(root);
                double size = group.Sum(i => i.Size);
                if (queued) value.Held += size; else value.Added += size;
                value.Free = free;
                volumes[root] = value;
                scratch = Math.Max(scratch, group.Max(i => i.Scratch));
            }
        }
        Collect(pending, false);
        Collect(_jobs.Where(j => j.Status.Pending).Select(j => j.Demand), true);
        // Temporary recovery files are reused serially. Existing checkpoints
        // already reduce free space and must not be added as another batch.
        if (RecoveryFolder is { } folder)
        {
            double? free = Available(folder, out string root);
            var (add, held, _, _) = volumes.GetValueOrDefault(root);
            volumes[root] = (add, held, scratch, free);
        }
        List<string> summary = [];
        foreach (var (root, (size, held, temp, free)) in volumes)
        {
            if (size == 0 && temp == 0) continue;
            if (size > 0 && free < held + size + 1)
                issues.Add($"Insufficient space on {root}. {held:N1} MiB queued, {size:N1} MiB requested, {free:N1} MiB free.");
            string available = free.HasValue ? $"{free:N1} MiB free" : "free space unknown";
            string extra = held == 0 ? "" : $" + {held:N1} MiB queued";
            if (temp > 0)
            {
                extra += $" + up to {temp:N1} MiB recovery";
                if (free < size + held + temp + 16) extra += " (limited)";
            }
            summary.Add($"{root}   {size:N1} MiB{extra}   ·   {available}");
        }
        return [.. summary];
    }

    private double? RecentRate()
    {
        var ratios = _jobs.Where(j => j.Status.State == ExportState.Complete && j.WorkSeconds > 0)
            .TakeLast(9).Select(j => j.Status.Active.TotalSeconds / j.WorkSeconds)
            .Where(r => r is > 0 and < 1000).Order().ToArray();
        return ratios.Length == 0 ? null : (ratios[(ratios.Length - 1) / 2] + ratios[ratios.Length / 2]) / 2;
    }

    internal TimeSpan RemainingWork()
    {
        lock (_journal)
        {
            double rate = RecentRate() ?? 1, total = 0;
            foreach (var job in _jobs)
            {
                var status = job.Status;
                if (!status.Pending) continue;
                double left = job.Demand.Work * rate * (1 - status.Fraction);
                if (status.Remaining is { } estimate)
                    left += (estimate.TotalSeconds - left) * Math.Clamp(status.Fraction * 2, 0, 1);
                total += Math.Max(0, left);
            }
            return TimeSpan.FromSeconds(Math.Min(1e8, total));
        }
    }

    private int Target(AudioExportJob job, int direction, out int from)
    {
        from = _waiting.FindIndex(w => w.Job == job);
        if (from < 0 || !job.Status.Pending) return -1;
        int target = from;
        for (int i = from + Math.Sign(direction); i >= 0 && i < _waiting.Count; i += Math.Sign(direction))
        {
            if (!_waiting[i].Job.Status.Pending) continue;
            target = i;
            if (direction is -1 or 1) break;
        }
        return target == from ? -1 : target;
    }

    internal bool CanMove(AudioExportJob job, int direction)
    {
        lock (_journal) return direction != 0 && Target(job, direction, out _) >= 0;
    }

    internal bool MoveWaiting(AudioExportJob job, int direction)
    {
        lock (_journal)
        {
            if (direction == 0) return false;
            int to = Target(job, direction, out int from);
            if (to < 0) return false;
            var work = _waiting[from];
            int a = _jobs.IndexOf(job), b = _jobs.IndexOf(_waiting[to].Job);
            _jobs.RemoveAt(a);
            _jobs.Insert(b, job);
            Save();
            if (_path != null && !CanRestore)
            {
                _jobs.RemoveAt(b);
                _jobs.Insert(a, job);
                throw new IOException(Warning ?? "Queue recovery is unavailable.");
            }
            _waiting.RemoveAt(from);
            _waiting.Insert(to, work);
            return true;
        }
    }
}
