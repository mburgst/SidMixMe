using SidMixMe.Sid;

namespace SidMixMe.Mixing;

public static partial class Blend
{
    /// <summary>Suggest the start of the overlap on each source, in arranged seconds.
    /// A cue takes priority. A measured intro or outro must not discard a large
    /// part of a tune, nor move the edit into an adjacent transition.</summary>
    public static (double? MixOut, double? MixIn) SuggestPoints(Clip old, Clip next, int bars, bool cut = false)
    {
        double end = OwnOut(old), begin = next.FadeIn?.WasIn ?? next.In;
        double low = Math.Max(old.In, old.FadeIn?.Tempo?.To ?? old.FadeIn?.To ?? 0);
        double high = Math.Min(next.Out, next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out);
        double period = 240 / (old.Bpm ?? 120);
        double span = cut ? 0 : bars * period;
        while (span > period && (span > (end - low) / 2 || span > (high - begin) / 2)) span /= 2;
        double? leave = old.Cues.Where(c => c >= (low + end) / 2 && c <= end - span).Select(c => (double?)c).LastOrDefault();
        double? enter = next.Cues.Where(c => c >= begin && c < (begin + high) / 2).Select(c => (double?)c).FirstOrDefault();
        if (leave is null && end - low > span)
        {
            double at = end;
            if (old.Loop is null && old.Analysis is { } known)
            {
                double measured = known.RhythmEnd ?? known.Exit;
                if (measured >= end - 0.15 * (end - low) && measured <= end && measured - span > low)
                    at = measured;
            }
            leave = old.Bpm is null ? at - span : Beats.Lines(old, low, at - span + Near)
                .Where(b => b.Number % BeatsPerBar == 0).Select(b => (double?)b.At).LastOrDefault();
            if (leave <= low + Near) leave = null;
        }
        if (enter is null && high > begin)
        {
            double at = begin;
            if (next.Loop is null && next.Analysis is { } known)
            {
                double measured = known.RhythmStart ?? known.Entry;
                if (measured >= begin && measured - begin <= (high - begin) * 0.2 && measured + span <= high)
                    at = measured;
            }
            enter = next.Bpm is null ? at : Beats.Lines(next, Math.Max(begin, at - 0.05), high)
                .Where(b => b.Number % BeatsPerBar == 0).Select(b => (double?)b.At).FirstOrDefault();
        }
        return (leave, enter);
    }

    private static bool Uncertain(Clip clip) => !clip.GridByHand && clip.Analysis is { Confidence: < 0.60 };

    private static string? Smart(Clip old, Clip next, BlendOptions project)
    {
        double gap = old.Bpm is double a && next.Bpm is double b
            ? Math.Abs(Math.Log2(Beats.Fold(a / b))) : 0;
        double cap = project.MaxTempoPercent / 100.0;
        FadeCause? free = old.Bpm is null || next.Bpm is null ? FadeCause.MissingBeat
            : Uncertain(old) || Uncertain(next) ? FadeCause.UncertainBeat
            : cap > 0 && Math.Pow(2, gap) * (1 - cap) > 1 + cap + Near ? FadeCause.TempoLimit
            : cap == 0 && gap > 0.24 ? FadeCause.LargeGap : null;

        bool clash = old.Key is not null && next.Key is not null && !MusicKey.Fits(MusicKey.OfClip(old), MusicKey.OfClip(next));
        double room = Math.Min(old.Out - old.In, next.Out - next.In) / 2;
        double bar = 240 / Math.Min(old.Bpm ?? 120, next.Bpm ?? 120);
        bool cramped = room < bar * 4;
        // The global bar setting is a ceiling. A wide gap, short intro or
        // harmonic clash calls for Quick. Very close pairs can use Long Mix.
        int wanted = free.HasValue || cramped || clash || gap > 0.14 ? 2 : gap < 0.04 && room >= 16 * bar ? 16 : 8;
        int bars = Math.Min(wanted, project.Bars);
        while (bars > 1 && bars * bar > room) bars /= 2;
        TransitionShape shape = wanted == 2 ? TransitionShape.Linear
            : project.SwapBass && gap > 0.05 ? TransitionShape.Mixer : TransitionShape.Smooth;
        var (leave, enter) = SuggestPoints(old, next, bars);
        if (free.HasValue)
        {
            // A short fade should use the measured tail instead of cutting the
            // last two bars to a fraction of their intended length.
            if (old.Cues.Count == 0) leave = null;
        }
        var settings = new TransitionSettings(bars, shape, free.HasValue ? TransitionTempo.Keep : TransitionTempo.Match,
            shape == TransitionShape.Mixer, leave, enter);
        var options = project with { Bars = bars, SwapBass = settings.SwapBass, SmartTransitions = false };
        try
        {
            // The automatic choice is metadata on the generated fade. It must
            // never turn this into a hand-edited transition on Update mix.
            next.Transition = settings;
            string? done = free.HasValue ? ByTime(old, next, options, free.Value) : Draw(old, next, options);
            if (done is null)
            {
                next.Transition = settings = settings with { MixIn = null, MixOut = null };
                done = free.HasValue ? ByTime(old, next, options, free.Value) : Draw(old, next, options);
            }
            if (done is null && !free.HasValue)
            {
                next.Transition = settings = new TransitionSettings(1, TransitionShape.Linear, TransitionTempo.Keep, false);
                done = ByTime(old, next, options with { Bars = 1, SwapBass = false }, FadeCause.ByChoice);
            }
            if (done is null) return null;
            next.FadeIn = next.FadeIn! with { Automatic = settings };
            return $"Auto · {AutoName(settings)} · {done}";
        }
        finally { next.Transition = null; }
    }

    public static string AutoName(TransitionSettings choice) => choice.Shape switch
    {
        TransitionShape.Linear => "Quick",
        TransitionShape.Mixer => "DJ",
        _ => choice.Bars >= 16 ? "Long Mix" : "Smooth"
    };
}
