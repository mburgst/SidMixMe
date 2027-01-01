using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

public enum TransitionKind { Matched, Faded, Sequential, Manual, HardCut }

[JsonConverter(typeof(JsonStringEnumConverter<FadeCause>))]
public enum FadeCause { MissingBeat, TempoLimit, ManualTempo, NoGlideRoom, ByChoice, UncertainBeat, LargeGap }

/// <summary>Why a timed fade was drawn. Keep this with the fade when project defaults change.</summary>
public sealed record TimedFade(FadeCause Cause, int Bars, int MaxTempoPercent, int? ExitLimit = null, int? EntryLimit = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TempoBounds? ExitBounds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TempoBounds? EntryBounds { get; init; }
    // Per-tune overrides at the time of the fade. Zero means protected and -1 unlimited.
    internal string Limits()
    {
        string Label(int? value) => (value ?? (MaxTempoPercent > 0 ? MaxTempoPercent : -1)) switch
        { -1 => "unlimited", 0 => "protected", int percent => $"±{percent}%" };
        string left = ExitBounds?.Describe(ExitLimit ?? MaxTempoPercent) ?? Label(ExitLimit);
        string right = EntryBounds?.Describe(EntryLimit ?? MaxTempoPercent) ?? Label(EntryLimit);
        return left == right ? left : $"{left} → {right}";
    }

    [JsonIgnore]
    internal bool IsValid => Enum.IsDefined(Cause) && Bars is > 0 and <= int.MaxValue / 4
        && ExitLimit is not (< -1 or >= 100) && EntryLimit is not (< -1 or >= 100)
        && ExitBounds is not { Valid: false } && EntryBounds is not { Valid: false }
        && MaxTempoPercent is >= 0 and < 100 && (ExitBounds != null || EntryBounds != null || MaxTempoPercent > 0 || ExitLimit >= 0 || EntryLimit >= 0 || Cause is FadeCause.MissingBeat or FadeCause.ByChoice
            or FadeCause.UncertainBeat or FadeCause.LargeGap);
}

/// <summary>One transition as it currently stands on the timeline.</summary>
public sealed record TransitionInfo(Clip From, Clip To, TransitionKind Kind, string? Reason)
{
    public bool HasIssue => Reason is not null;
}

public static partial class Blend
{
    /// <summary>Report every adjacent pair, including manual moves and projects saved before timed fades were marked.</summary>
    public static IReadOnlyList<TransitionInfo> Transitions(Mix mix)
    {
        List<Clip> order = InOrder(mix);
        var result = new List<TransitionInfo>(Math.Max(0, order.Count - 1));
        for (int i = 1; i < order.Count; i++)
            result.Add(Describe(order[i - 1], order[i]));
        return result;
    }

    // The bridge planner already has the clips in playback order.
    internal static TransitionRating Edge(Clip old, Clip next, AutoMixOptions options) =>
        AutoMix.Rate(Describe(old, next), options);

    private static TransitionInfo Describe(Clip old, Clip next)
    {
        TimeMap x = new(old.Speed, old.Tempo), y = new(next.Speed, next.Tempo);
        double start = old.Start - x.ToHeard(old.In), incoming = next.Start - y.ToHeard(next.In);
        double gap = next.Start - (start + x.ToHeard(old.Out));
        string? missing = MissingBeat(old, next);
        if (gap > 0.001)
            return new(old, next, TransitionKind.Manual, $"Gap of {gap:0.###} s before the next tune.");
        if (gap >= -Near)
        {
            if (next.Transition?.Shape == TransitionShape.HardCut && old.FadeOut is { } exit && next.FadeIn is { } entry
                && exit.From == exit.To && entry.From == entry.To && Math.Abs(old.Out - exit.To) < Near && Math.Abs(next.In - entry.From) < Near)
                return new(old, next, TransitionKind.HardCut, missing);
            double duration = Math.Min(x.ToHeard(old.Out) - x.ToHeard(old.In), y.ToHeard(next.Out) - y.ToHeard(next.In));
            string reason = duration < 1 ? "Too short for a crossfade." : missing ?? CutReason(old, next);
            return new(old, next, TransitionKind.Sequential, reason);
        }
        if (old.FadeOut is not { } left || next.FadeIn is not { } right)
            return new(old, next, TransitionKind.Manual, missing);
        if (Math.Abs(start + x.ToHeard(left.From) - (incoming + y.ToHeard(right.From))) > 0.001
            || Math.Abs(start + x.ToHeard(left.To) - (incoming + y.ToHeard(right.To))) > 0.001)
            return new(old, next, TransitionKind.Manual, "The fades no longer line up. Blend again to realign them.");
        if ((right.Timed ?? left.Timed) is { } timed)
            return new(old, next, TransitionKind.Faded, timed.Cause == FadeCause.ByChoice ? null : Reason(old, next, timed));
        // Automatic matching can use steady local sections even when there
        // is no single tempo for the whole tune. This survives a cache miss.
        if (right.Automatic is { Tempo: TransitionTempo.Match })
            return new(old, next, TransitionKind.Matched, null);
        return missing is null ? new(old, next, TransitionKind.Matched, null) : new(old, next, TransitionKind.Faded, missing);
    }

    private static string CutReason(Clip old, Clip next)
    {
        double bar = BeatsPerBar * 60 / old.Bpm!.Value;
        if (old.TransitionCue(false, (old.In + old.Out) / 2, old.Out) + bar > old.Out)
            return "The exit cue leaves less than one bar.";
        if (old.Out - old.In < 2 * bar || next.Out - next.In < 2 * BeatsPerBar * 60 / next.Bpm!.Value)
            return "Too little room for a full bar.";
        return "No overlap at this cut. Check the trims and cues.";
    }

    private static string? MissingBeat(Clip old, Clip next) => (old.Bpm, next.Bpm) switch
    {
        (null, null) => "No steady beat in either tune.",
        (null, _) => $"No steady beat in \"{old.Title}\".",
        (_, null) => $"No steady beat in \"{next.Title}\".",
        _ => null
    };

    private static string Reason(Clip old, Clip next, TimedFade fade) => fade.Cause switch
    {
        FadeCause.TempoLimit => $"No common tempo within {fade.Limits()}. Try a bridge tune or a free fade.",
        FadeCause.ManualTempo => $"The manual tempo lies outside {fade.Limits()}. Check the base tempo and curve.",
        FadeCause.NoGlideRoom => $"Too little room to glide within {fade.Limits()}. Try fewer bars.",
        FadeCause.UncertainBeat => "Uncertain beat grid. Check the beat before synchronising.",
        FadeCause.LargeGap => "Widely different tempos. A short free fade keeps both speeds.",
        _ => MissingBeat(old, next) ?? "No steady beat when this fade was made. Try blending again."
    };
}
