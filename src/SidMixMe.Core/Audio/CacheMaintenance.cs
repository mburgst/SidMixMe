using SidMixMe.Library;
using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal enum CacheKind { Stems, Registers, Analysis, Levels, Checkpoints, Auditions }

/// <summary>Disk and session caches have different lifetimes. Export recovery
/// belongs to the queue, so it is counted but never removed here.</summary>
internal sealed record CacheMaintenance(long Stems, long Registers, long RegisterMemory, long Index, long Details,
    int Levels, int Points, long Recovery, long LevelBytes, long PointBytes, long AuditionBytes)
{
    internal static CacheMaintenance Read(StemService stems, TuneFacts facts)
    {
        static long Bytes(string folder, string pattern)
        {
            long sum = 0;
            if (Directory.Exists(folder))
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles(pattern))
                    if (file.LinkTarget == null) sum += file.Length;
            return sum;
        }
        var (levels, points) = ExportReuse.Count(stems);
        return new(Bytes(AppFolders.Cache, "*.stems"), Bytes(AppFolders.Cache, "*.sidrec"), stems.Status.RecordingBytes,
            Bytes(facts.Cache.Folder, "songs.idx"), Bytes(facts.Cache.Folder, "*.detail"),
            levels, points, Bytes(Path.Combine(AppFolders.Data, "audio-exports.json.resume"), "*"),
            MasterReportCache.Bytes, MixerPointCache.Bytes, DjAuditionCache.Bytes);
    }

    internal static async Task Clear(StemService stems, TuneFacts facts, CacheKind kind)
    {
        switch (kind)
        {
            case CacheKind.Stems:
            case CacheKind.Registers:
                await stems.ClearCache(kind == CacheKind.Registers).ConfigureAwait(false);
                break;
            case CacheKind.Analysis:
                await facts.ClearCache().ConfigureAwait(false);
                break;
            case CacheKind.Levels:
            case CacheKind.Checkpoints:
                ExportReuse.Clear(stems, kind == CacheKind.Levels);
                break;
            case CacheKind.Auditions:
                DjAuditionCache.For(stems).Clear();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
