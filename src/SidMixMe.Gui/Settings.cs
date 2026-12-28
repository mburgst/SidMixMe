using System.Text.Json;

namespace SidMixMe.Gui;

internal sealed class Settings
{
    public string? HvscFolder { get; set; }
    public List<string> Folders { get; set; } = [];
    public bool Snap { get; set; } = true;
    public int BlendBars { get; set; } = 8;
    public bool SwapBass { get; set; } = true;
    /// <summary>All tunes of a mix at the median of their tempos instead of each at its own.</summary>
    public bool MedianTempo { get; set; }
    public int MaxTempoPercent { get; set; }
    public int CacheGiB { get; set; } = 20;
    public List<string> Recent { get; set; } = [];

    public void Remember(string path)
    {
        string full = Path.GetFullPath(path);
        Recent.RemoveAll(p => SamePath(p, full));
        Recent.Insert(0, full);
        if (Recent.Count > 10) Recent.RemoveRange(10, Recent.Count - 10);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Seconds that a mix made of the setlist plays of each tune at most; 0 for whole tunes.</summary>
    public int MostSeconds { get; set; } = 180;
    public bool FittingFirst { get; set; }

    /// <summary>The sound tunes begin with; null is the usual one.</summary>
    public Mixing.ChipSound? NewTunes { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public Mixing.AutoMixOptions Defaults
    {
        get => new(MostSeconds, BlendBars, SwapBass, MedianTempo, MaxTempoPercent);
        set => (MostSeconds, BlendBars, SwapBass, MedianTempo, MaxTempoPercent) =
            (value.MostSeconds, value.Bars, value.SwapBass, value.MedianTempo, value.MaxTempoPercent);
    }

    private static string FilePath => Path.Combine(AppFolders.Data, "settings.json");

    public static Settings Load()
    {
        Settings settings;
        try { settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { settings = new(); }
        if (settings.NewTunes is { IsValid: false })
            settings.NewTunes = null;
        if (!settings.Defaults.IsValid)
            settings.Defaults = new();
        settings.Folders ??= [];
        settings.Recent = [.. (settings.Recent ?? []).Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)).Take(10)];
        if (settings.CacheGiB is not (1 or 5 or 10 or 20 or 50)) settings.CacheGiB = 20;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        settings.HvscFolder ??= new[] { @"C:\C64\C64Music", @"C:\HVSC\C64Music", Path.Combine(home, "C64Music"), Path.Combine(home, "HVSC", "C64Music") }
            .FirstOrDefault(Directory.Exists);
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppFolders.Data);
            string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The program works without; the settings are asked for again.
        }
    }
}
