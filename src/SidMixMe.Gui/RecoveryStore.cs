namespace SidMixMe.Gui;

/// <summary>One editing session owns its snapshots. Another instance can pick them up only after the owner has gone.</summary>
internal sealed class RecoveryStore : IDisposable
{
    private static string Root => Path.Combine(AppFolders.Data, "recovery");
    private readonly string _id;
    private readonly FileStream _lease;
    private readonly Lock _gate = new();
    private bool _disposed;
    private string? _last;
    public string Name { get; }
    public string[] Files => [.. Directory.GetFiles(Root, _id + "-*.sidmix").OrderDescending(StringComparer.Ordinal)];

    private RecoveryStore(string id, FileStream lease, string name) => (_id, _lease, Name) = (id, lease, name);

    public static RecoveryStore Start(string? project)
    {
        Directory.CreateDirectory(Root);
        string id = Guid.NewGuid().ToString("N");
        string name = Path.GetFileName(project) ?? "New mix";
        var lease = new FileStream(Path.Combine(Root, id + ".session"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            using var writer = new StreamWriter(lease, leaveOpen: true);
            writer.Write(name);
            return new RecoveryStore(id, lease, name);
        }
        catch { lease.Dispose(); throw; }
    }

    /// <summary>Caller must release the lease if recovery is postponed.</summary>
    public static IEnumerable<RecoveryStore> Interrupted()
    {
        if (!Directory.Exists(Root)) yield break;
        foreach (string marker in Directory.GetFiles(Root, "*.session").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            string id = Path.GetFileNameWithoutExtension(marker);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            FileStream? lease = null;
            RecoveryStore store;
            try
            {
                lease = new FileStream(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                using var reader = new StreamReader(lease, leaveOpen: true);
                store = new RecoveryStore(id, lease, reader.ReadToEnd());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lease?.Dispose();
                continue;
            }
            bool empty;
            try
            {
                foreach (string temp in Directory.GetFiles(Root, id + "-*.sidmix.tmp")) File.Delete(temp);
                empty = store.Files.Length == 0;
            }
            catch { store.Dispose(); throw; }
            if (empty) store.Discard();
            else yield return store;
        }
    }

    /// <summary>The editor passes immutable JSON with absolute paths so a package can be restored outside its folder.</summary>
    public async Task WriteAsync(string snapshot)
    {
        if (snapshot == _last) return;
        string path = Path.Combine(Root, $"{_id}-{DateTime.UtcNow.Ticks:D19}.sidmix");
        string temp = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, snapshot).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed) return;
                File.Move(temp, path);
                foreach (string old in Files.Skip(5)) File.Delete(old);
                _last = snapshot;
            }
        }
        finally { File.Delete(temp); }
    }

    /// <summary>Only after an explicit save, discard or clean close.</summary>
    public void Discard()
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                foreach (string file in Files) File.Delete(file);
            }
            finally { Dispose(); }
            File.Delete(_lease.Name);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _lease.Dispose();
        }
    }
}
