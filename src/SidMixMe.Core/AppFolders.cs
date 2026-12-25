namespace SidMixMe;

public static class AppFolders
{
    /// <summary>Set to a folder, this keeps settings and cache there; the checks use it.</summary>
    public const string OverrideVariable = "SIDMIXME_DIR";

    private static string? Override => Environment.GetEnvironmentVariable(OverrideVariable) is { Length: > 0 } folder ? folder : null;

    /// <summary>Settings and the search index.</summary>
    public static string Data => Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SidMixMe");

    /// <summary>For the C64 ROMs of those who have them; an update of the program leaves it alone.</summary>
    public static string Roms => Path.Combine(Data, "roms");

    /// <summary>Recordings and rendered voices; everything here can be made again.</summary>
    public static string Cache => Path.Combine(Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SidMixMe"), "cache");
}
