using System.Text.Json.Serialization;

namespace SidMixMe.Mixing;

public sealed partial class Clip
{
    // Original SID seconds. A change of speed or a project move cannot move the notes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MixRange[]? MustPlay { get; set; }

    internal bool HasHighlights => MustPlay is { Length: > 0 };
    internal double FirstHighlight => HasHighlights ? Expand(MustPlay![0].From, false) : double.PositiveInfinity;
    internal double LastHighlight => HasHighlights ? Expand(MustPlay![^1].To, true) : 0;

    internal double Expand(double time, bool end) => Loop is { } loop &&
        (time >= loop.To || end && time > loop.From) ? time + (loop.Times - 1) * (loop.To - loop.From) : time;

    internal bool CoversHighlight(double from, double to) => MustPlay?.Any(p =>
        Expand(p.From, false) < to && Expand(p.To, true) > from) == true;

    internal bool ValidHighlights()
    {
        if (MustPlay == null) return true;
        double previous = 0;
        foreach (var part in MustPlay)
        {
            if (part is not { IsValid: true } || part.From < previous || part.To > Length) return false;
            previous = part.To;
        }
        return true;
    }

    internal static MixRange[] MergeHighlights(IEnumerable<MixRange> ranges)
    {
        List<MixRange> result = [];
        foreach (var entry in ranges.OrderBy(r => r.From))
            if (result.Count > 0 && result[^1].To >= entry.From)
                result[^1] = new(result[^1].From, Math.Max(result[^1].To, entry.To));
            else result.Add(entry);
        return [.. result];
    }
}

public static partial class Blend
{
    // Try the same beat and phrase choices as for an unconstrained mix. Discard
    // both sides of any overlap touching a highlighted source interval.
    private static string? Draw(Clip old, Clip next, BlendOptions options, bool automatic = false)
    {
        if (automatic || !(old.HasHighlights || next.HasHighlights))
            return DrawCore(old, next, options, automatic);
        Clip before = old.Copy(), after = next.Copy();
        string? status = DrawCore(old, next, options, false);
        if (status != null && old.Out >= old.LastHighlight && next.In <= next.FirstHighlight &&
            (old.FadeOut?.From ?? old.Out) >= old.LastHighlight &&
            (next.FadeIn?.To ?? next.In) <= next.FirstHighlight) return status;
        Restore(old, before);
        Restore(next, after);
        // Explicit settings are a single request. Don't silently change their shape or cues.
        if (next.Transition != null) return null;
        return ByTime(old, next, options, FadeCause.ByChoice, clearHighlights: true);
    }
}
