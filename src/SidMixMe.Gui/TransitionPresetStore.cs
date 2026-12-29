using System.Text.Json;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

/// <summary>Local templates. Projects contain the actual settings and need no external preset file.</summary>
internal static class TransitionPresetStore
{
    internal const int NameLength = 36;
    private static string PathName => Path.Combine(AppFolders.Data, "transition-presets.json");

    public static List<TransitionPreset> Load()
    {
        List<TransitionPreset> presets = [.. TransitionPreset.BuiltIn];
        if (!File.Exists(PathName)) return presets;
        var saved = JsonSerializer.Deserialize<List<TransitionPreset>>(File.ReadAllText(PathName), Mix.Json)
            ?? throw new InvalidDataException("Empty transition preset file.");
        foreach (var preset in saved)
        {
            Validate(presets, preset);
            presets.Add(preset);
        }
        return presets;
    }

    private static void Validate(List<TransitionPreset> library, TransitionPreset? preset)
    {
        if (preset is null || string.IsNullOrWhiteSpace(preset.Name) || preset.Name.Length > NameLength
            || preset.Name.Any(char.IsControl) || preset.Settings is not { IsValid: true })
            throw new InvalidDataException("Enter a name and a valid transition.");
        if (library.Any(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase))
            || preset.Name is "Project defaults" or "Custom")
            throw new InvalidDataException("This preset name is already in use.");
    }

    public static List<TransitionPreset> Save(string name, TransitionSettings settings)
    {
        var presets = Load();
        TransitionPreset add = new(name.Trim(), settings);
        Validate(presets, add);
        presets.Add(add);
        Directory.CreateDirectory(AppFolders.Data);
        string temporary = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(presets.Skip(TransitionPreset.BuiltIn.Count), Mix.Json));
            File.Move(temporary, PathName, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return presets;
    }
}
