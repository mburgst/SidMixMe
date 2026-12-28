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

    /// <summary>Seconds that a mix made of the setlist plays of each tune at most; 0 for whole tunes.</summary>
    public int MostSeconds { get; set; } = 180;
    public bool FittingFirst { get; set; }

    /// <summary>The sound tunes begin with; null is the usual one.</summary>
    public Mixing.ChipSound? NewTunes { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public Mixing.AutoMixOptions Defaults
    {
        get => new(MostSeconds, BlendBars, SwapBass, MedianTempo);
        set => (MostSeconds, BlendBars, SwapBass, MedianTempo) = (value.MostSeconds, value.Bars, value.SwapBass, value.MedianTempo);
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
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The program works without; the settings are asked for again.
        }
    }
}
