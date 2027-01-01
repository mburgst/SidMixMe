using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Named versions use the ordinary portable mix format. Each file
/// contains an independent arrangement and setlist, with no embedded audio.</summary>
internal static class StudioStorage
{
    private static string Root => Path.Combine(AppFolders.Data, "studio-drafts");

    internal static string[] Names() => !Directory.Exists(Root) ? [] :
        [.. Directory.EnumerateFiles(Root, "draft-*.sidmix")
            .Where(p => new FileInfo(p).LinkTarget == null)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(p => Path.GetFileNameWithoutExtension(p)[6..]).Where(Valid)];

    private static bool Valid(string name) => name.Length is > 0 and <= 48 && name.Trim() == name &&
        name.All(c => !char.IsControl(c) && !"\\/:*?\"<>|".Contains(c));

    private static string FileOf(string name)
    {
        if (!Valid(name)) throw new ArgumentException("Enter a draft name of up to 48 characters without file separators.");
        return Path.Combine(Root, $"draft-{name}.sidmix");
    }

    internal static void Save(string name, Mix draft, string? hvsc, bool replace = false)
    {
        string path = FileOf(name);
        Directory.CreateDirectory(Root);
        if (!replace && Names().Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("This name already exists. Choose another or replace the saved draft.");
        string stage = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            MixFile.Save(stage, draft, hvsc);
            File.Move(stage, path, replace);
        }
        finally { File.Delete(stage); }
    }

    internal static Mix Load(string name, string? hvsc) => MixFile.Load(FileOf(name), hvsc);
    internal static void Delete(string name) => File.Delete(FileOf(name));
}

/// <summary>Reuse the normal recovery leases and recovery dialog. The Studio
/// keeps each published step immutable so saving can run off the UI thread.
/// Coalesce pending snapshots to one, even if the user repeats Undo rapidly.</summary>
internal sealed class StudioRecovery
{
    private RecoveryStore? _store;
    private Mix? _pending;
    private Task? _writing;
    internal Action<string>? Failed { get; set; }

    internal void Capture(Mix mix)
    {
        _pending = mix;
        if (_writing == null || _writing.IsCompleted) _writing = Drain();
    }

    private async Task Drain()
    {
        while (_pending is { } snapshot)
        {
            _pending = null;
            try
            {
                _store ??= RecoveryStore.Start("Mix Studio");
                string text = await Task.Run(snapshot.ToJson);
                await _store.WriteAsync(text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Failed?.Invoke($"Draft recovery unavailable. {ex.Message}");
            }
        }
    }

    internal async Task Finish(bool clean)
    {
        if (clean) _pending = null;
        if (_writing != null) await _writing;
        if (_store == null) return;
        try
        {
            if (clean) _store.Discard();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Failed?.Invoke($"Cannot retire draft backup. {ex.Message}"); }
        finally { _store.Dispose(); }
    }
}
