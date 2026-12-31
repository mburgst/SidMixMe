using SidMixMe.Files;
using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal sealed record VariantDestination(MixVariant Variant, string Path, VariantProfile Profile)
{
    internal static VariantDestination InFolder(MixVariant variant, string folder, string fallback)
    {
        var profile = variant.Profile ?? new VariantProfile(fallback, new());
        string safe = string.Concat(variant.Name.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c)).Trim(' ', '.');
        string name = "SidMixMe - " + (safe.Length > 0 ? safe : "Variant") + profile.Primary;
        return new(variant, System.IO.Path.Combine(System.IO.Path.GetFullPath(folder), name), profile);
    }
}

internal sealed record PlannedVariant(string Name, string Path, string Snapshot, VariantProfile Profile,
    double SizeMiB, double RecoveryMiB, double Seconds, bool Renamed)
{
    internal IEnumerable<string> Outputs => ExportReview.Paths(Path, Profile.Options);
    public override string ToString() =>
        $"{(Renamed ? "↳ " : "")}{Name}   ·   {Profile.Formats}   ·   {SizeMiB:N1} MiB   ·   {System.IO.Path.GetFileName(Path)}";
}

internal sealed record VariantBatch(PlannedVariant[] Items, string[] Issues, string[] Volumes, bool Measured)
{
    internal double SizeMiB => Items.Sum(i => i.SizeMiB);
    internal double Seconds => Items.Sum(i => i.Seconds);
    internal int Conflicts => Items.Count(i => i.Renamed);
}

internal sealed partial class AudioExportQueue
{
    // Reserve sidecars and secondary formats too. Interrupted jobs may still
    // need every one of these paths, even when no file has been published yet.
    private HashSet<string> ReservedOutputs(AudioExportJob? except = null) =>
        _jobs.Where(j => j != except && (j.Status is { Pending: true } or { State: ExportState.Interrupted }))
             .SelectMany(j => ExportReview.Paths(j.Path, j.Options)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal VariantBatch PlanVariants(VariantDestination[] destinations, CancellationToken token = default)
    {
        if (destinations.Length == 0) throw new ArgumentException("Select at least one variant.");
        HashSet<string> taken;
        double[] ratios;
        lock (_journal)
        {
            taken = ReservedOutputs();
            ratios = [.. _jobs.Where(j => j.Status.State == ExportState.Complete && j.WorkSeconds > 0)
                .TakeLast(9).Select(j => j.Status.Active.TotalSeconds / j.WorkSeconds)
                .Where(r => r is > 0 and < 1000).Order()];
        }
        // All encoders consume the same render pass. Use the recent median
        // per pass, falling back to real time until a full export has finished.
        double ratio = ratios.Length == 0 ? 1 : ratios[ratios.Length / 2];
        List<PlannedVariant> planned = [];
        List<string> issues = [];
        foreach (var (variant, requested, profile) in destinations)
        {
            token.ThrowIfCancellationRequested();
            profile.Validate();
            Mix mix = variant.State;
            string path = Path.GetFullPath(requested);
            if (mix.Clips.Count == 0 || !Path.GetExtension(path).Equals(profile.Primary, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Check the format and timeline of {variant.Name}.");
            string stem = path[..^profile.Primary.Length];
            var options = profile.Options;
            string[] outputs;
            int index = 1;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                outputs = [.. ExportReview.Paths(path, options)];
                if (!outputs.Any(p => taken.Contains(p) || File.Exists(p) || Directory.Exists(p))) break;
                path = $"{stem} ({++index}){profile.Primary}";
            }
            taken.UnionWith(outputs);
            try { ExportReview.ValidateFormat(mix, path, options); }
            catch (InvalidOperationException ex) { issues.Add($"{variant.Name}: {ex.Message}"); }
            planned.Add(new(variant.Name, path, mix.ToJson(), profile, options.TotalMiB(mix, profile.Primary),
                options.RecoveryMiB(mix, profile.Primary), AudioExportJob.EstimateWork(mix, options) * ratio, index > 1));
        }
        var sources = new Mix { Clips = [.. destinations.SelectMany(d => MixExport.Required(d.Variant.State, null))] };
        foreach (var source in ProjectRepair.Inspect(sources, token))
            issues.Add($"Missing or changed SID: {source.Name}");
        var volumes = CheckSpace(planned, issues);
        return new([.. planned], [.. issues], volumes, ratios.Length > 0);
    }

    private string[] CheckSpace(IReadOnlyList<PlannedVariant> items, List<string> issues)
    {
        var volumes = new Dictionary<string, (double Size, double Scratch, double? Free)>();
        foreach (var group in items.GroupBy(item => Path.GetDirectoryName(item.Path)!))
        {
            if (!Directory.Exists(group.Key)) issues.Add($"Folder unavailable: {group.Key}");
            double? free = AudioExportOptions.AvailableMiB(group.First().Path, out string root);
            volumes[root] = (volumes.GetValueOrDefault(root).Size + group.Sum(i => i.SizeMiB), 0, free);
        }
        // Jobs run serially. Only one checkpoint file is needed at a time.
        // Insufficient space for optional checkpoints doesn't block an export.
        if (RecoveryFolder is { } folder)
        {
            double? free = AudioExportOptions.AvailableMiB(folder, out string root);
            volumes[root] = (volumes.GetValueOrDefault(root).Size, items.Max(i => i.RecoveryMiB), free);
        }
        List<string> summary = [];
        foreach (var (root, (size, scratch, free)) in volumes)
        {
            if (size > 0 && free < size + 1) issues.Add($"Insufficient space on {root}.");
            string available = free.HasValue ? $"{free:N1} MiB free" : "free space unknown";
            string extra = scratch == 0 ? "" : $" + up to {scratch:N1} MiB recovery";
            if (scratch > 0 && free < size + scratch + 16) extra += " (limited)";
            summary.Add($"{root}   {size:N1} MiB{extra}   ·   {available}");
        }
        return [.. summary];
    }

    internal IReadOnlyList<AudioExportJob> QueueVariants(VariantBatch batch, bool paused = false)
    {
        if (batch.Issues.Length > 0) throw new IOException(batch.Issues[0]);
        List<string> issues = [];
        CheckSpace(batch.Items, issues);
        if (issues.Count > 0) throw new IOException(issues[0]);
        lock (_journal)
        {
            var taken = ReservedOutputs();
            foreach (string output in batch.Items.SelectMany(i => i.Outputs))
                if (!taken.Add(output) || File.Exists(output) || Directory.Exists(output))
                    throw new IOException($"{Path.GetFileName(output)} is no longer available. Review the batch again.");

            // Freeze precisely the paths and settings shown in the review. No
            // worker starts before one atomic journal replacement succeeds.
            var jobs = batch.Items.Select(i => NewJob(i.Path, i.Snapshot, i.Profile.Options, null, paused)).ToArray();
            CommitBatch(jobs);
            return jobs;
        }
    }
}
