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
        double? history;
        lock (_journal)
        {
            taken = ReservedOutputs();
            history = RecentRate();
        }
        double ratio = history ?? 1;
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
        string[] volumes;
        lock (_journal)
            volumes = CheckSpace(planned.Select(i => new ExportDemand(i.Path, i.SizeMiB, i.RecoveryMiB, 0)), issues);
        return new([.. planned], [.. issues], volumes, history.HasValue);
    }

    internal IReadOnlyList<AudioExportJob> QueueVariants(VariantBatch batch, bool paused = false)
    {
        if (batch.Issues.Length > 0) throw new IOException(batch.Issues[0]);
        lock (_journal)
        {
            List<string> issues = [];
            CheckSpace(batch.Items.Select(i => new ExportDemand(i.Path, i.SizeMiB, i.RecoveryMiB, 0)), issues);
            if (issues.Count > 0) throw new IOException(issues[0]);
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
