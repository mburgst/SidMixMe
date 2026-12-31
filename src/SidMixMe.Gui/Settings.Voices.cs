using System.Collections.Concurrent;
using SidMixMe.Mixing;

namespace SidMixMe.Gui;

internal sealed partial class Settings
{
    // Match the tune's contents and subtune, regardless of a move or HVSC relocation.
    public ConcurrentDictionary<string, VoiceMap> VoiceDefaults { get; set; } = new();

    internal VoiceMap? RememberedRoles(Clip clip)
    {
        if (clip.Md5 is not { Length: > 0 } hash ||
            VoiceDefaults?.GetValueOrDefault(SavedGrid.Key(hash, clip.Song)) is not { Active: false } map ||
            !map.Valid(clip) || !map.Edited) return null;
        return map;
    }

    internal void RememberRoles(Clip clip, VoiceMap? map)
    {
        if (clip.Md5 is not { Length: > 0 } hash) return;
        VoiceDefaults ??= new();
        string key = SavedGrid.Key(hash, clip.Song);
        // Keep the original section boundaries. Solo and mute belong to an individual mix.
        var saved = map == null ? null : map with { Solo = null, Mute = null };
        if (saved != null && saved.Valid(clip) && saved.Edited) VoiceDefaults[key] = saved;
        else VoiceDefaults.TryRemove(key, out _);
    }
}
