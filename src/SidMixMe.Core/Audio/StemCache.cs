namespace SidMixMe.Audio;

/// <summary>Coalesces cache maintenance. Neither directory scans nor deletes run on the UI thread.</summary>
internal sealed class StemCache(string folder, Func<string, bool> inUse)
{
    private readonly Lock _gate = new();
    private Task? _worker;
    private bool _dirty;
    private long _limit, _bytes;

    public long Bytes => Interlocked.Read(ref _bytes);
    public long Limit
    {
        get => Interlocked.Read(ref _limit);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            Interlocked.Exchange(ref _limit, value);
            Refresh();
        }
    }

    public Task Refresh()
    {
        lock (_gate)
        {
            _dirty = true;
            return _worker ??= Task.Run(Sweep);
        }
    }

    internal Task Clear(bool registers)
    {
        if (Directory.Exists(folder))
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles(registers ? "*.sidrec" : "*.stems"))
            {
                if (file.LinkTarget != null || inUse(Path.GetFileNameWithoutExtension(file.Name))) continue;
                try { file.Delete(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return Refresh();
    }

    private void Sweep()
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_dirty)
                {
                    _worker = null;
                    return;
                }
                _dirty = false;
            }
            Interlocked.Exchange(ref _bytes, Prune(folder, Limit, inUse));
        }
    }

    /// <summary>Keep the most recently used files. Active clips can temporarily exceed the limit.</summary>
    internal static long Prune(string folder, long limit, Func<string, bool> inUse)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        long bytes = 0;
        try
        {
            if (!Directory.Exists(folder))
                return 0;
            FileInfo[] files = [.. new DirectoryInfo(folder).EnumerateFiles().Where(f => f.Extension is ".stems" or ".sidrec")];
            bytes = files.Sum(f => f.Length);
            if (bytes <= limit)
                return bytes;
            foreach (FileInfo file in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (bytes <= limit)
                    break;
                if (inUse(Path.GetFileNameWithoutExtension(file.Name)))
                    continue;
                try
                {
                    long length = file.Length;
                    file.Delete();
                    bytes -= length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A locked file must not prevent the rest of the sweep.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A concurrent move or a temporarily unavailable folder. Retry on the next change.
        }
        return bytes;
    }
}
