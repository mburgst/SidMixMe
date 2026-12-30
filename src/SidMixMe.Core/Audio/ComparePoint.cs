using SidMixMe.Mixing;

namespace SidMixMe.Audio;

/// <summary>Beat clock at the entry of a transition. A missing grid maps relative
/// loop position instead. The device keeps its queue and monotonically increasing clock.</summary>
internal readonly record struct ComparePoint(long Entry, double BeatFrames)
{
    public static ComparePoint For(Clip incoming)
    {
        double rate = new TimeMap(incoming.Speed, incoming.Tempo).TempoAt(incoming.In);
        double bpm = (Beats.Tempo(incoming, incoming.In) ?? 0) * rate;
        return new((long)(incoming.Start * Player.SampleRate), bpm > 0 ? 60 * Player.SampleRate / bpm : 0);
    }

    public long Map(long at, PlaybackLoop a, ComparePoint b, PlaybackLoop target)
    {
        long size = target.End - target.Start;
        if (BeatFrames > 0 && b.BeatFrames > 0)
        {
            double frame = b.Entry + (at - Entry) / BeatFrames * b.BeatFrames;
            // Keep the beat in its bar even if B is a shorter transition.
            double bar = 4 * b.BeatFrames;
            if (frame < target.Start) frame += Math.Ceiling((target.Start - frame) / bar) * bar;
            if (frame >= target.End) frame -= (Math.Floor((frame - target.End) / bar) + 1) * bar;
            if (frame >= target.Start && frame < target.End)
                return Math.Clamp((long)Math.Round(frame), target.Start, target.End - 1);
        }
        return target.Start + (long)((double)(at - a.Start) / (a.End - a.Start) * size);
    }
}
