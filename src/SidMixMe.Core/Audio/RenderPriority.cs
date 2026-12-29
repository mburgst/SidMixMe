using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>A snapshot of one occurrence of a tune. Split clips can share one rendering.</summary>
internal readonly record struct RenderSlot(double Start, double End, string File, int Song, bool Audible)
{
    public RenderSlot(Clip clip, bool anySolo) : this(clip.Start, MixPlan.EndOf(clip), clip.File, clip.Song,
        !clip.Mute && (!anySolo || clip.Solo)) { }
}

/// <summary>Only a worker looking for its next job needs to walk the timeline.</summary>
internal sealed class RenderPriority
{
    public double Position, VisibleFrom, VisibleTo;
    public string? Audition;
    public int Song;

    public double NextStart(IEnumerable<RenderSlot> timeline)
    {
        double next = double.PositiveInfinity;
        foreach (RenderSlot slot in timeline)
            if (slot.Audible && slot.Start > Position)
                next = Math.Min(next, slot.Start);
        return next;
    }

    public (int Rank, double Distance) Of(RenderSlot slot, double next)
    {
        if (slot.Audible && slot.Start <= Position && Position < slot.End)
            return (0, 0);
        if (slot.Audible && slot.Start == next)
            return (1, 0);
        if (slot.File == Audition && (Song == 0 || slot.Song == Song))
            return (2, 0);
        // After the immediate successor, pre-roll the rest of the coming
        // half-minute in playback order, even while looking elsewhere.
        if (slot.Audible && slot.Start > Position && slot.Start - Position <= 30)
            return (3, slot.Start - Position);
        int rank = slot.Start < VisibleTo && slot.End > VisibleFrom ? 4 : 5;
        return (rank, Math.Abs(slot.Start - Position));
    }
}
