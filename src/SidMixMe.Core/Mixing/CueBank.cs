using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

// Auto keeps the first-half / last-half behaviour of existing projects.
[JsonConverter(typeof(JsonStringEnumConverter<HotCueKind>))]
public enum HotCueKind { Auto, MixIn, MixOut, Drop, Break, Loop, Jump }

/// <summary>A cue belongs to a subtune, before any looping, trimming or tempo automation.</summary>
public sealed record HotCue(int Slot, double At, string Name, int Colour,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] HotCueKind Kind = HotCueKind.Auto)
{
    public const int Slots = 8;
    public const int MaxName = 32;

    internal static bool Valid(HotCue[]? cues)
    {
        if (cues is null) return true;
        int seen = 0;
        if (cues.Length > Slots) return false;
        foreach (var cue in cues)
        {
            if (cue is null || cue.Slot is < 0 or >= Slots || (seen & (1 << cue.Slot)) != 0 ||
                !double.IsFinite(cue.At) || cue.At < 0 || cue.Colour is < 0 or >= Slots || !Enum.IsDefined(cue.Kind) ||
                string.IsNullOrWhiteSpace(cue.Name) || cue.Name.Length > MaxName || cue.Name.Any(char.IsControl)) return false;
            seen |= 1 << cue.Slot;
        }
        return true;
    }
}

/// <summary>Reset the bar and pulse at a specific source position. The previous grid remains intact before it.</summary>
public sealed record BeatAnchor(double At, double Bpm)
{
    public const int MaxCount = 128;

    internal static bool Valid(BeatAnchor[]? anchors)
    {
        if (anchors is null) return true;
        if (anchors.Length > MaxCount) return false;
        double previous = -1;
        foreach (var anchor in anchors)
        {
            if (anchor is null || !double.IsFinite(anchor.At) || anchor.At < 0 || anchor.At <= previous ||
                !(anchor.Bpm is >= Beats.MinBpm and <= Beats.MaxBpm)) return false;
            previous = anchor.At;
        }
        return true;
    }
}
