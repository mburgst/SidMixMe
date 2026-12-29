using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

/// <summary>One side of a SID handover. Voice numbers skip the shared sample/filter track on each chip.</summary>
public sealed record VoiceFade(VoiceTransition Mode, int Voice, TransitionShape Shape)
{
    [JsonIgnore]
    internal bool IsValid => Mode != VoiceTransition.Off && Enum.IsDefined(Mode) && Voice is >= 1 and <= 9 && Enum.IsDefined(Shape);

    [JsonIgnore]
    internal bool PerVoice => Mode != VoiceTransition.FilterSweep;

    /// <summary>An auto assignment is resolved on application so playback never requires the analyser.</summary>
    internal static VoiceFade? Resolve(Clip clip, TransitionSettings? settings, bool incoming, double at)
    {
        if (settings is null || settings.Voices == VoiceTransition.Off) return null;
        int voice = incoming ? settings.InVoice : settings.OutVoice;
        int count = Math.Clamp(clip.Tracks.Count / Clip.TracksPerChip * 3, 3, 9);
        if (voice <= 0 || voice > count) voice = Suggested(clip, settings.Voices, at);
        return new(settings.Voices, Math.Clamp(voice, 1, count), settings.Shape);
    }

    public static int Suggested(Clip clip, VoiceTransition mode, double? at = null)
    {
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
        if (clip.FadeIn is { Voice.PerVoice: true } enter && at <= enter.To)
            return enter.Voice.Gain(track, at, enter, true);
        if (clip.FadeOut is { Voice.PerVoice: true } leave && at >= leave.From)
            return leave.Voice.Gain(track, at, leave, false);
        return 1;
    }

    internal double Gain(int track, double at, BlendMark mark, bool incoming)
    {
        double t = Progress(mark, at);
        int voice = track % Clip.TracksPerChip == 3 ? 0 : track - track / Clip.TracksPerChip + 1;
        bool selected = voice == Voice;
        // A multi-SID tune has several sets of three oscillators. Stage the
        // corresponding voices together. The fourth (samples) uses the full fade.
        int step = (voice - Voice + 9) % 3;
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
