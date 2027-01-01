namespace SidMixMe.Mixing;

public sealed record TempoBounds(int? Down, int? Up)
{
    internal bool Valid => Down is not (< 0 or > 99) && Up is not (< 0 or > 99);
    internal string Describe(int limit)
    {
        static string Side(int? value, int cap) => value.HasValue ? $"{value}%" : cap > 0 ? $"{cap}%" : "∞";
        return $"−{Side(Down, limit)} / +{Side(Up, limit)}";
    }
}

/// <summary>What the timeline is playing, including a local grid change and the next automation point.</summary>
public sealed record TempoReading(double? Original, double? Base, double? Current, double? Target, double Factor, string Cause)
{
    public static TempoReading At(Clip clip, double arranged) => At(clip, arranged, new TimeMap(clip.Speed, clip.Tempo));

    internal static TempoReading At(Clip clip, double arranged, TimeMap playback)
    {
        double at = Math.Clamp(arranged, clip.In, clip.Out);
        double? original = Beats.Tempo(clip, at);
        double factor = playback.TempoAt(at);
        int following = clip.Tempo.UpperBound(at + 1e-6);
        double to = clip.FadeIn?.Tempo is { } entry && entry.From <= at && at < entry.To ? Math.Min(entry.To, clip.Out)
            : clip.FadeOut?.Tempo is { } exit && exit.From <= at && at < exit.To ? Math.Min(exit.To, clip.Out)
            : following < clip.Tempo.Points.Count ? Math.Min(clip.Out, clip.Tempo.Points[following].At) : clip.Out;
        double? target = Beats.Tempo(clip, to) * playback.TempoAt(to);
        string cause = clip.ProtectTempo ? "Original tempo protected"
            : Blend.AutomaticAt(clip, at) ? "Automatic transition"
            : Math.Abs(clip.Tempo.At(at) - 1) > 1e-6 ? "Manual curve"
            : clip.SpeedByHand ? "Manual base tempo"
            : clip.SpeedFromLeader ? "Match the beat"
            : clip.Speed != 1 ? "Automatic base tempo (median)"
            : "Original tempo";
        return new(original, original * clip.Speed, original * factor, target, factor, cause);
    }
}

public static partial class Blend
{
    private static bool Within(Glide? glide, double at) => glide is not null && at >= glide.From - Near && at <= glide.To + Near;
    public static bool AutomaticAt(Clip clip, double at) => Within(clip.FadeIn?.Tempo, at) || Within(clip.FadeOut?.Tempo, at);

    // Editing a generated segment takes ownership of that segment only. Its earlier
    // saved points must no longer replace the user's drawing on the next blend.
    public static void TakeTempoPoint(Clip clip, double at)
    {
        if (clip.FadeIn is { } entry && Within(entry.Tempo, at)) clip.FadeIn = entry with { Tempo = null };
        if (clip.FadeOut is { } exit && Within(exit.Tempo, at)) clip.FadeOut = exit with { Tempo = null };
    }

    public static bool HasAutomaticTempo(Clip clip) => !clip.SpeedByHand && clip.Speed != 1
        || clip.FadeIn?.Tempo is not null || clip.FadeOut?.Tempo is not null;

    /// <summary>Restore the user's underlying ramp and realign neighbouring fades at the new speed.</summary>
    public static void ResetAutomatic(Mix mix, Clip clip, BlendOptions options)
    {
        if (!HasAutomaticTempo(clip) || Protected(mix).Contains(clip)) return;
        clip.Tempo = OwnTempo(clip);
        if (!clip.SpeedByHand) clip.Speed = 1;
        clip.SpeedFromLeader = false;
        if (clip.FadeIn is { } entry) clip.FadeIn = entry with { Tempo = null };
        if (clip.FadeOut is { } exit) clip.FadeOut = exit with { Tempo = null };
        Again(mix, clip, options with { KeepCurves = true });
    }

    // A block edit on the setlist must not scan and sort the timeline for each row.
    private static bool UpdatePolicy(Clip clip, bool protect, int? limit, TempoBounds? bounds)
    {
        if (limit is < 0 or >= 100) throw new ArgumentOutOfRangeException(nameof(limit));
        if (bounds is { Valid: false }) throw new ArgumentOutOfRangeException(nameof(bounds));
        if (clip.ProtectTempo == protect && clip.TempoLimit == limit && clip.Directional == bounds) return false;
        clip.Directional = bounds;
        clip.TempoLimit = limit;
        clip.ProtectTempo = protect;
        return true;
    }

    internal static void SetListTempoPolicy(Clip clip, bool protect, int? limit, TempoBounds? bounds)
    {
        if (clip.Locked || clip.LockTransition || !UpdatePolicy(clip, protect, limit, bounds) || !protect) return;
        clip.Speed = 1;
        clip.SpeedByHand = clip.SpeedFromLeader = false;
        SetDrift(clip, 1);
    }

    public static void SetTempoPolicy(Mix mix, Clip clip, bool protect, int? limit, BlendOptions options, TempoBounds? bounds = null)
    {
        if (!mix.Clips.Contains(clip))
        {
            SetListTempoPolicy(clip, protect, limit, bounds);
            return;
        }
        if (Protected(mix).Contains(clip) || !UpdatePolicy(clip, protect, limit, bounds)) return;
        if (protect)
            ResetTempo(mix, [clip], options);
        else
        {
            if (!clip.SpeedByHand) clip.Speed = LimitedSpeed(clip, clip.Speed, options);
            Again(mix, clip, options);
        }
    }
}
