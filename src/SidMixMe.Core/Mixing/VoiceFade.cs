using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>One side of a SID handover. Voice numbers skip the shared sample/filter track on each chip.</summary>
public sealed record VoiceFade(VoiceTransition Mode, int Voice, TransitionShape Shape)
{
    internal readonly record struct Step(double From, int Number);
    // Null preserves fixed handovers and older projects. Automatic transitions
    // freeze the selected source-time changes so they work on another machine.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Step[]? Route { get; init; }

    internal bool Valid(Clip clip)
    {
        if (Mode == VoiceTransition.Off || !Enum.IsDefined(Mode) || Voice is < 1 or > 9 || !Enum.IsDefined(Shape))
            return false;
        if (Route is null) return true;
        if (Role(Mode) is null || Route.Length > 0 && Route[0].From != 0) return false;
        double last = -1;
        foreach (var step in Route)
        {
            if (!(step.From > last && step.From < clip.Length) || step.Number < 0 ||
                step.Number > clip.OscillatorCount) return false;
            last = step.From;
        }
        return true;
    }

    private static VoiceRole? Role(VoiceTransition mode) => mode switch
    {
        VoiceTransition.BassFirst => VoiceRole.Bass,
        VoiceTransition.DrumsOnly => VoiceRole.Drums,
        VoiceTransition.MelodySwap => VoiceRole.Melody,
        _ => null
    };

    internal VoiceFade Follow(VoiceMap map, double source)
    {
        if (Role(Mode) is not { } role) return this;
        List<Step> path = [];
        foreach (var section in map.Regions)
        {
            int voice = section.Number(role);
            if (path.Count == 0 || path[^1].Number != voice) path.Add(new(section.From, voice));
        }
        int centre = map.Regions[map.IndexAt(source)].Number(role);
        return this with { Voice = centre > 0 ? centre : Voice, Route = [.. path] };
    }

    [JsonIgnore]
    internal bool PerVoice => Mode != VoiceTransition.FilterSweep;

    /// <summary>An auto assignment is resolved on application so playback never requires the analyser.</summary>
    internal static VoiceFade? Resolve(Clip clip, TransitionSettings? settings, bool incoming, double at)
    {
        if (settings is null || settings.Voices == VoiceTransition.Off) return null;
        int voice = incoming ? settings.InVoice : settings.OutVoice;
        int count = clip.OscillatorCount;
        if (voice > 0 && voice <= count) return new(settings.Voices, voice, settings.Shape);
        int choice = Math.Clamp(Suggested(clip, settings.Voices, at), 1, count);
        var fade = new VoiceFade(settings.Voices, choice, settings.Shape);
        if (Role(settings.Voices) == null) return fade;
        var map = clip.RoleMap ?? VoiceMap.Detect(clip);
        return map == null ? fade with { Route = [] } : fade.Follow(map, clip.ToTune(at));
    }

    public static int Suggested(Clip clip, VoiceTransition mode, double? at = null)
    {
        if (Role(mode) is { } role && clip.RoleMap is { } map &&
            map.Regions[map.IndexAt(clip.ToTune(at ?? clip.In))].Number(role) is > 0 and var selected)
            return selected;
        var roles = (at.HasValue ? clip.Analysis?.Sections?.At(clip.ToTune(at.Value))?.Roles : null) ?? clip.Analysis?.Roles;
        return mode switch
        {
            VoiceTransition.BassFirst => roles?.Bass ?? 1,
            VoiceTransition.DrumsOnly => roles?.Drums ?? 3,
            VoiceTransition.MelodySwap => roles?.Melody ?? 2,
            _ => 1
        };
    }

    internal static double Gain(Clip clip, int track, double at)
    {
        bool incoming = clip.FadeIn is { Voice.PerVoice: true } enter && at <= enter.To;
        BlendMark? mark = incoming ? clip.FadeIn :
            clip.FadeOut is { Voice.PerVoice: true } leave && at >= leave.From ? leave : null;
        VoiceMap? map = clip.RoleMap is { Active: true } roles ? roles : null;
        if (mark == null && map == null) return 1;
        double source = at;
        if (map != null || mark?.Voice?.Route is { Length: > 0 })
        {
            if (track < clip.Tracks.Count && clip.Tracks[track].Loop is { } loop && at >= loop.To && at < loop.Until)
                source = loop.From + (at - loop.From) % (loop.To - loop.From);
            source = clip.ToTune(source);
        }
        double gain = map?.Gain(Oscillator(track), source) ?? 1;
        return gain == 0 || mark == null ? gain : gain * mark.Voice!.Gain(track, at, mark, incoming, source);
    }

    private static int Oscillator(int track) => track % Clip.TracksPerChip == 3 ? 0 : track - track / Clip.TracksPerChip + 1;

    internal double Gain(int track, double at, BlendMark mark, bool incoming, double? source = null)
    {
        double t = Progress(mark, at), position = source ?? at;
        int voice = Oscillator(track);
        if (Route is not { Length: > 0 } path) return Level(voice, Voice, t, incoming);
        int lo = 0, hi = path.Length;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (path[mid].From <= position) lo = mid;
            else hi = mid;
        }
        double gain = Level(voice, path[lo].Number, t, incoming);
        if (lo == 0 || position >= path[lo].From + 0.008) return gain;
        return double.Lerp(Level(voice, path[lo - 1].Number, t, incoming), gain, (position - path[lo].From) / 0.008);
    }

    private double Level(int voice, int focus, double t, bool incoming)
    {
        bool selected = voice != 0 && voice == focus;
        // A multi-SID tune has several sets of three oscillators. Stage the
        // corresponding voices together. The fourth (samples) uses the full fade.
        int step = (voice - focus + 9) % 3;
        (double start, double span) = Mode switch
        {
            VoiceTransition.BassFirst => selected ? (0, 0.33) : (0.25, 0.75),
            VoiceTransition.DrumsOnly => selected ? (0.72, 0.28) : incoming ? (0.35, 0.65) : (0, 0.28),
            VoiceTransition.MelodySwap when selected => (0.43, 0.14),
            VoiceTransition.VoiceByVoice when voice > 0 => (step / 3.0, 1.0 / 3),
            VoiceTransition.Breakdown when voice > 0 => ((incoming ? 0.5 : 0) + step / 6.0, 1.0 / 6),
            VoiceTransition.Breakdown => (incoming ? 0.5 : 0, 0.5),
            _ => (0, 1)
        };
        double fade = Math.Clamp((t - start) / span, 0, 1);
        double fraction = incoming ? fade : 1 - fade;
        return Shape switch
        {
            TransitionShape.Smooth => Math.Sin(Math.PI * 0.5 * fraction),
            TransitionShape.Mixer => Math.Min(1, fraction * 2),
            _ => fraction
        };
    }

    internal static double Filter(Clip clip, double at)
    {
        if (clip.FadeIn is { Voice.Mode: VoiceTransition.FilterSweep } enter && at <= enter.To)
            return -0.85 * (1 - Progress(enter, at));
        if (clip.FadeOut is { Voice.Mode: VoiceTransition.FilterSweep } leave && at >= leave.From)
            return 0.85 * Progress(leave, at);
        return 0;
    }

    private static double Progress(BlendMark mark, double at) =>
        Math.Clamp((at - mark.From) / Math.Max(0.0001, mark.To - mark.From), 0, 1);
}
