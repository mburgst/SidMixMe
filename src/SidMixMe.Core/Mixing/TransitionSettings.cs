using System.Text.Json.Serialization;
using SidMixMe.Audio;

namespace SidMixMe.Mixing;

[JsonConverter(typeof(JsonStringEnumConverter<TransitionShape>))]
public enum TransitionShape { Mixer, Smooth, Linear, EchoOut, HardCut }

[JsonConverter(typeof(JsonStringEnumConverter<TransitionTempo>))]
public enum TransitionTempo { Match, Keep, Original }

[JsonConverter(typeof(JsonStringEnumConverter<VoiceTransition>))]
public enum VoiceTransition { Off, BassFirst, DrumsOnly, MelodySwap, VoiceByVoice, Breakdown, FilterSweep }

/// <summary>Stored with the incoming clip, independent of changes to the preset library.</summary>
public sealed record TransitionSettings(int Bars, TransitionShape Shape, TransitionTempo Tempo, bool SwapBass,
    double? MixOut = null, double? MixIn = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] VoiceTransition Voices = VoiceTransition.Off,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int OutVoice = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int InVoice = 0)
{
    [JsonIgnore]
    public bool IsValid => Bars is >= 1 and <= 32 && Enum.IsDefined(Shape) && Enum.IsDefined(Tempo)
        && Enum.IsDefined(Voices) && OutVoice is >= 0 and <= 9 && InVoice is >= 0 and <= 9
        && ValidTime(MixOut) && ValidTime(MixIn);

    private static bool ValidTime(double? at) => at is null || at >= 0 && double.IsFinite(at.Value);
}

public sealed record TransitionPreset(string Name, TransitionSettings Settings)
{
    public static IReadOnlyList<TransitionPreset> BuiltIn { get; } =
    [
        new("Smooth", new(8, TransitionShape.Smooth, TransitionTempo.Match, false)),
        new("Quick", new(2, TransitionShape.Linear, TransitionTempo.Match, false)),
        new("DJ", new(8, TransitionShape.Mixer, TransitionTempo.Match, true)),
        new("Long Mix", new(16, TransitionShape.Smooth, TransitionTempo.Match, false)),
        new("Echo Out", new(4, TransitionShape.EchoOut, TransitionTempo.Match, false)),
        new("Classic C64", new(1, TransitionShape.Linear, TransitionTempo.Original, false)),
        new("Hard Cut", new(1, TransitionShape.HardCut, TransitionTempo.Keep, false))
    ];
}

public static partial class Blend
{
    /// <summary>A locked incoming transition fixes both tunes, even if neither has its own lock.</summary>
    public static HashSet<Clip> Protected(Mix mix)
    {
        HashSet<Clip> frozen = [];
        Clip? previous = null;
        foreach (Clip clip in InOrder(mix))
        {
            if (clip.Locked || clip.LockTransition)
                frozen.Add(clip);
            if (clip.LockTransition && previous is not null)
                frozen.Add(previous);
            previous = clip;
        }
        return frozen;
    }

    public static bool CanEdit(Mix mix, Clip old, Clip next)
    {
        var frozen = Protected(mix);
        return !frozen.Contains(old) && !frozen.Contains(next) && Previous(mix, next) == old;
    }

    /// <summary>Apply a local choice, or null to return to the project's automatic settings.</summary>
    public static string? Edit(Mix mix, Clip old, Clip next, TransitionSettings? settings, BlendOptions? defaults = null)
    {
        if (settings is { IsValid: false } || !CanEdit(mix, old, next)) return null;
        TransitionSettings? previous = next.Transition;
        next.Transition = settings;
        string? done = Between(mix, old, next, defaults ?? mix.Options?.Blend ?? new BlendOptions());
        if (done is null) next.Transition = previous;
        return done;
    }

    /// <summary>Hard cuts have two zero-length marks to undo only the trims, never a fader.</summary>
    private static string? CutOnBeat(Clip old, Clip next)
    {
        double oldMin = Math.Max(old.In + 0.001, old.FadeIn?.Tempo?.To ?? old.FadeIn?.To ?? old.In);
        double nextMax = Math.Min(next.Out - 0.001, next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out);
        if (oldMin >= old.Out || nextMax <= next.In) return null;
        double outCue = old.CuePoints.LastOrDefault(c => c >= Math.Max(oldMin, (old.In + old.Out) / 2) && c <= old.Out, old.Out);
        double inCue = next.CuePoints.FirstOrDefault(c => c >= next.In && c <= Math.Min(nextMax, (next.In + next.Out) / 2), next.In);
        double exit = next.Transition?.MixOut ?? (old.Bpm is null ? outCue : Beats.Lines(old, oldMin, old.Out + Near)
            .Select(b => b.At).DefaultIfEmpty(double.NaN).MinBy(at => Math.Abs(at - outCue)));
        double entry = next.Transition?.MixIn ?? (next.Bpm is null ? inCue : Beats.Lines(next, next.In, nextMax)
            .Select(b => b.At).DefaultIfEmpty(double.NaN).MinBy(at => Math.Abs(at - inCue)));
        if (!double.IsFinite(exit) || !double.IsFinite(entry) || exit < oldMin || exit > old.Out
            || entry < next.In || entry > nextMax) return null;
        old.FadeOut = new(exit, exit, old.Out);
        next.FadeIn = new(entry, entry, WasIn: next.In);
        SetOut(old, exit);
        next.In = entry;
        next.Start = MixPlan.EndOf(old);
        return MissingBeat(old, next) is { } missing ? $"Direct cut. {missing}"
            : next.Transition is { MixOut: not null } or { MixIn: not null } ? "Hard cut at the selected points" : "Hard cut on the beat";
    }

    /// <summary>Keep adjacent glides intact. Return to exactly 1x for the overlap only.</summary>
    private static Glide? OriginalTempo(Clip clip, double length, bool outgoing)
    {
        if (!clip.ChangesTempo) return null;
        double start = outgoing ? clip.Out - length : clip.In;
        double end = outgoing ? clip.Out : clip.In + length;
        double from = outgoing ? Math.Max(clip.FadeIn?.Tempo?.To ?? clip.FadeIn?.To ?? clip.In, start - 1) : start;
        double to = outgoing ? end : Math.Min(clip.FadeOut?.Tempo?.From ?? clip.FadeOut?.From ?? clip.Out, end + 1);
        double before = clip.Tempo.At(from), after = clip.Tempo.At(to);
        Glide undo = Cut(clip.Tempo, from, to);
        if (from < start) clip.Tempo.Add(from, before);
        clip.Tempo.Add(start, 1 / clip.Speed);
        clip.Tempo.Add(end, 1 / clip.Speed);
        if (to > end) clip.Tempo.Add(to, after);
        return undo;
    }

    private static void Crossfade(Curve old, Curve next, double start, double end, double anchor, double nextEnd, TransitionShape shape)
    {
        double a = old.At(start), b = next.At(nextEnd);
        old.Points.RemoveAll(p => p.At >= start);
        next.Points.RemoveAll(p => p.At <= nextEnd);
        int steps = shape == TransitionShape.Smooth ? 12 : 1;
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            double up = shape == TransitionShape.Smooth ? Math.Sin(t * Math.PI / 2) : t;
            double down = shape == TransitionShape.Smooth && t < 1 ? Math.Cos(t * Math.PI / 2) : 1 - t;
            old.Add(start + (end - start) * t, a * down);
            next.Add(anchor + (nextEnd - anchor) * t, b * up);
        }
    }
}
