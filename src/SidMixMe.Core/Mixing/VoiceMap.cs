using System.Text.Json.Serialization;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal enum VoiceRole { Bass, Drums, Melody, Arpeggio }

/// <summary>One-based oscillator numbers, skipping each chip's fourth track.
/// Zero means absent. A correction of -1 follows the original estimate.</summary>
internal readonly record struct VoiceNumbers(int Bass, int Drums, int Melody, int Arpeggio)
{
    internal static VoiceNumbers Auto => new(-1, -1, -1, -1);

    internal int this[VoiceRole role] => role switch
    {
        VoiceRole.Bass => Bass, VoiceRole.Drums => Drums, VoiceRole.Melody => Melody, _ => Arpeggio
    };

    internal VoiceNumbers With(VoiceRole role, int oscillator) => role switch
    {
        VoiceRole.Bass => this with { Bass = oscillator },
        VoiceRole.Drums => this with { Drums = oscillator },
        VoiceRole.Melody => this with { Melody = oscillator },
        _ => this with { Arpeggio = oscillator }
    };

    internal bool Valid(int min, int max) => Bass >= min && Bass <= max && Drums >= min && Drums <= max &&
        Melody >= min && Melody <= max && Arpeggio >= min && Arpeggio <= max;
}

internal sealed record VoiceRegion(double From, double To, VoiceNumbers Estimate, VoiceNumbers Changes)
{
    internal int Number(VoiceRole role) => Changes[role] < 0 ? Estimate[role] : Changes[role];
}

/// <summary>Source-time decisions survive trimming, looping and loading a mix without its analysis cache.
/// Regions and their arrays are shared across draft snapshots and never edited in place.</summary>
internal sealed record VoiceMap(VoiceRegion[] Regions, VoiceRole? Solo = null, VoiceRole? Mute = null)
{
    internal bool Active => Solo.HasValue || Mute.HasValue;
    internal bool Edited => Active || Regions.Any(p => p.Changes != VoiceNumbers.Auto);
    internal object? Audible => !Active ? null : new
    {
        Solo, Mute,
        Sections = Regions.Select(r => new { r.From, r.To, Keep = Solo is { } s ? r.Number(s) : 0,
            Drop = Mute is { } m ? r.Number(m) : 0 })
    };

    internal bool Valid(Clip clip)
    {
        if (Regions is not { Length: > 0 } || Solo is { } s && !Enum.IsDefined(s) ||
            Mute is { } m && !Enum.IsDefined(m) || Solo != null && Solo == Mute) return false;
        int maximum = clip.OscillatorCount;
        double from = 0;
        foreach (var region in Regions)
        {
            if (region is null || region.From != from || !(region.To > from && region.To <= clip.Length + 0.1)
                || !region.Estimate.Valid(0, maximum) || !region.Changes.Valid(-1, maximum)) return false;
            from = region.To;
        }
        return true;
    }

    internal static VoiceMap? Detect(Clip clip)
    {
        if (clip.Analysis?.Sections is not { Items.Length: > 0 } sections) return null;
        return new([.. sections.Items.Select(section =>
        {
            var r = section.Roles;
            var evidence = section.VoiceEvidence;
            var estimate = r == null ? default : new VoiceNumbers(
                evidence is { Bass: 0 } ? 0 : r.Bass, evidence is { Drums: 0 } ? 0 : r.Drums,
                evidence is { Melody: 0 } ? 0 : r.Melody, evidence?.ArpeggioVoice ?? 0);
            return new VoiceRegion(section.From, Math.Min(section.To, clip.Length), estimate, VoiceNumbers.Auto);
        })]);
    }

    internal VoiceMap Correct(int index, VoiceRole role, int number)
    {
        var regions = (VoiceRegion[])Regions.Clone();
        var original = regions[index];
        regions[index] = original with { Changes = original.Changes.With(role, number) };
        return this with { Regions = regions };
    }

    internal int IndexAt(double source)
    {
        int lo = 0, hi = Regions.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Regions[mid].To <= source) lo = mid + 1;
            else hi = mid;
        }
        return Math.Min(lo, Regions.Length - 1);
    }

    internal double Gain(int voice, double source)
    {
        double Level(VoiceRegion r) => (Solo is not { } s || voice != 0 && voice == r.Number(s)) &&
            (Mute is not { } m || voice == 0 || voice != r.Number(m)) ? 1 : 0;
        int i = IndexAt(source);
        double gain = Level(Regions[i]);
        if (i == 0 || source >= Regions[i].From + 0.008) return gain;
        return double.Lerp(Level(Regions[i - 1]), gain, (source - Regions[i].From) / 0.008);
    }
}

public sealed partial class Clip
{
    internal int OscillatorCount => Math.Clamp(Tracks.Count / TracksPerChip * 3, 3, 9);

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal VoiceMap? RoleMap { get; set; }

    internal void UseRoles(VoiceMap map)
    {
        RoleMap = map.Edited ? map : null;
        BlendMark? Refresh(BlendMark? mark) => mark is { Voice.Route: not null }
            ? mark with { Voice = mark.Voice.Follow(map, ToTune((mark.From + mark.To) / 2)) } : mark;
        FadeIn = Refresh(FadeIn);
        FadeOut = Refresh(FadeOut);
    }

    internal void ClearRoles()
    {
        RoleMap = null;
        static BlendMark? Clear(BlendMark? mark) => mark is { Voice.Route: not null }
            ? mark with { Voice = mark.Voice with { Route = null } } : mark;
        FadeIn = Clear(FadeIn);
        FadeOut = Clear(FadeOut);
    }
}
