using SidMixMe.Sid;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    // Keep speed and phase when a measured figure lasts a different number
    // of beats. Only fit whole cycles inside the already protected slot.
    private static Insert? Resize(Insert pick, double period)
    {
        var slot = pick.Space;
        double room = slot.Bars * pick.Period;
        int plays = Math.Min(8, (int)Math.Floor((room + 1e-6) / period));
        if (plays < 2 || pick.From + plays * period > pick.Source.Clip.Length) return null;
        double scale = period * plays / room;
        return pick with { Period = period, Space = slot with { Bars = plays, Duration = slot.Duration * scale,
            Until = slot.From + (slot.Until - slot.From) * scale } };
    }

    private static Insert SelectCycle(Insert pick)
    {
        double cycle = Period(pick.Source.Clip, pick.Voice, pick.From, pick.Source.Part.To, pick.Period);
        return cycle == pick.Period ? pick : Resize(pick, cycle) ?? pick;
    }

    // Quote the exact bass cycle used in an earlier transition. Check the
    // actual notes against the new lead, even when both tunes share a key.
    private static Insert? Recall(Slot slot, SamplePhrase source, int limit)
    {
        var clip = source.Clip;
        var host = slot.Host;
        int bass = source.Voices.Bass, replace = host.Voices.Bass;
        if (bass == 0 || bass == source.Voices.Melody || replace == 0 || replace == host.Voices.Melody ||
            !Measured(clip) || !Measured(host.Clip) ||
            clip.Tracks[TrackIndex(bass)].Loop is not { Dj: true } loop ||
            loop.From < source.Part.From || loop.From >= source.Part.To ||
            Signature(clip, loop.From, bass) is { Height: 0 or > 55 } or { Notes: 0 }) return null;
        double bar = 240 / clip.Analysis!.Bpm!.Value;
        double heard = slot.Duration / slot.Bars;
        if (bar / heard > 1.65) bar /= 2;
        else if (bar / heard < 0.65) bar *= 2;
        else if (Math.Abs(bar * 0.75 / heard - 1) < 0.002) bar *= 0.75;
        double shift = Math.Abs(bar / heard - 1);
        if (shift > Math.Min(0.15, clip.LimitFor(limit, bar / heard)) + 1e-8) return null;
        var pick = Resize(new(slot, source, loop.From, bar, bass, VoiceRole.Bass, replace,
            slot.Score + 3.2 - 12 * shift), loop.To - loop.From);
        if (pick is null) return null;
        double? fit = SampleHarmony(pick, host.Voices.Melody);
        return fit >= (MusicKey.Fits(host.Key, source.Key) ? 0.05 : 0.35) ? pick : null;
    }

    private static double? SampleHarmony(Insert pick, int voice) =>
        FigureFit(pick.Source.Clip, pick.Voice, pick.From, pick.Period, pick.Period * pick.Space.Bars,
            pick.Space.Host.Clip, voice, pick.Space.From, pick.Space.Until - pick.Space.From);
}
