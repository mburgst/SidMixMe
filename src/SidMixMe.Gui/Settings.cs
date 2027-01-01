using System.Text.Json;

namespace SidMixMe.Gui;

internal sealed partial class Settings
{
    public string? HvscFolder { get; set; }
    public List<string> Folders { get; set; } = [];
    public bool Snap { get; set; } = true;
    public int BlendBars { get; set; } = 8;
    public bool SwapBass { get; set; } = true;
    /// <summary>All tunes of a mix at the median of their tempos instead of each at its own.</summary>
    public bool MedianTempo { get; set; }
    public bool DjMix { get; set; }
    public Mixing.DjMode DjStyle { get; set; }
    public bool UseLibrarySamples { get; set; }
    public Mixing.SampleIntensity Intensity { get; set; }
    public int SampleGap { get; set; }
    public List<Mixing.LibrarySample> Samples { get; set; } = [];
    public int MaxTempoPercent { get; set; }
    public bool LevelVolumes { get; set; }
    public bool SmartTransitions { get; set; }
    public System.Collections.Concurrent.ConcurrentDictionary<string, SavedGrid> Grids { get; set; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<string, Mixing.HotCue[]> HotCues { get; set; } = new();
    public int CacheGiB { get; set; } = 20;
    public string OutputDevice { get; set; } = "";
    public string OutputDeviceName { get; set; } = "";
    public string HeadphoneDevice { get; set; } = "";
    public string HeadphoneName { get; set; } = "";
    public int HeadphoneVolume { get; set; } = 50;
    public bool BridgeSubtunes { get; set; }
    public bool PreferFavourites { get; set; } = true;
    public bool ExcludeRepeats { get; set; } = true;
    public int BufferMilliseconds { get; set; } = Audio.Player.DefaultBufferMilliseconds;
    public bool AutoBuffer { get; set; }
    public bool AutoHeadphoneBuffer { get; set; }
    public System.Collections.Concurrent.ConcurrentDictionary<string, int> OutputBuffers { get; set; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<string, int> HeadphoneBuffers { get; set; } = new();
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
    public string LastSearch { get; set; } = "";
    public int BrowserPage { get; set; }
    public string? BrowserFile { get; set; }
    public int BrowserSong { get; set; }
    public SidMixMe.Library.ScanRequest? BackgroundScan { get; set; }
    public LibraryCriteria Library { get; set; } = new();
    public List<string> Favourites { get; set; } = [];
    public List<string> ListeningHistory { get; set; } = [];
    public Dictionary<string, int> Songs { get; set; } = [];

    public void Heard(string file)
    {
        string full = Path.GetFullPath(file);
        ListeningHistory.RemoveAll(p => SamePath(p, full));
        ListeningHistory.Insert(0, full);
        if (ListeningHistory.Count > 50) ListeningHistory.RemoveRange(50, ListeningHistory.Count - 50);
    }

    /// <summary>The sound tunes begin with; null is the usual one.</summary>
    public Mixing.ChipSound? NewTunes { get; set; }
    public List<Mixing.AutomationPattern> Patterns { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public Mixing.AutoMixOptions Defaults
    {
        get => new(MostSeconds, BlendBars, SwapBass, MedianTempo, MaxTempoPercent, LevelVolumes, SmartTransitions, DjMix: DjMix)
            { Mode = DjStyle, Intensity = Intensity, SampleGap = SampleGap };
        set => (MostSeconds, BlendBars, SwapBass, MedianTempo, MaxTempoPercent, LevelVolumes, SmartTransitions, DjMix, Intensity, SampleGap, DjStyle) =
            (value.MostSeconds, value.Bars, value.SwapBass, value.MedianTempo, value.MaxTempoPercent, value.LevelVolumes, value.SmartTransitions, value.DjMix,
                value.Intensity, value.SampleGap, value.Mode);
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
        settings.Patterns = [.. (settings.Patterns ?? []).Where(p => p is { Valid: true }).Take(128)];
        settings.Samples = [.. (settings.Samples ?? []).Where(p => p is { Valid: true }).DistinctBy(p => p.Id)];
        settings.Grids ??= new();
        settings.HotCues ??= new();
        foreach (var (key, cues) in settings.HotCues)
            if (cues is null || !Mixing.HotCue.Valid(cues)) settings.HotCues.TryRemove(key, out _);
        foreach (var (key, grid) in settings.Grids)
            if (grid is not { IsValid: true }) settings.Grids.TryRemove(key, out _);
        settings.Library ??= new();
        settings.LoadLibrary();
        settings.Songs ??= [];
        settings.LastSearch ??= "";
        settings.Favourites = [.. (settings.Favourites ?? []).Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)).Distinct()];
        settings.ListeningHistory = [.. (settings.ListeningHistory ?? []).Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)).Distinct().Take(50)];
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
            SaveLibrary();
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
