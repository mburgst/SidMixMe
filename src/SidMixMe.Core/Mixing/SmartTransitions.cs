using SidMixMe.Sid;

namespace SidMixMe.Mixing;

public static partial class Blend
{
    // Choose a steady passage near the actual trim. Consecutive windows with
    // the same pulse can support a longer fade. Never cross an uncertain break.
    private static TuneSection? Edge(Clip clip, bool incoming)
    {
        if (clip.Loop is not null) return null;
        double low = incoming ? clip.FadeIn?.WasIn ?? clip.In : Math.Max(clip.In, clip.FadeIn?.Tempo?.To ?? clip.FadeIn?.To ?? 0);
        double high = incoming ? clip.FadeOut?.Tempo?.From ?? clip.FadeOut?.From ?? clip.Out : OwnOut(clip);
        double mid = (low + high) / 2;
        double? cue = clip.TransitionCue(incoming, low, high, mid);
        if (clip.GridAnchors is { Length: > 0 } anchors && high > low)
        {
            double at = cue ?? (incoming ? low : high - 1e-6);
            var (origin, bpm, until) = Beats.Grid(clip, at);
            double first = Math.Max(low, anchors.LastOrDefault(a => a.At <= at)?.At ?? 0);
            if (bpm is not null && first < Math.Min(until, high))
                return new TuneSection(first, Math.Min(until, high), bpm, origin, 1, null);
        }
        if (clip.GridByHand || clip.Analysis?.Sections is not { } map) return null;
        int step = incoming ? 1 : -1;
        for (int i = incoming ? 0 : map.Items.Length - 1; i >= 0 && i < map.Items.Length; i += step)
        {
            var part = map.Items[i];
            if (!part.Stable || part.Bpm is not double tempo || part.From >= high || part.To <= low) continue;
            if (cue.HasValue && (cue < part.From || cue >= part.To)) continue;
            if (cue is null && (incoming ? part.From - low > (high - low) * 0.2 : high - part.To > (high - low) * 0.15)) continue;
            double from = part.From, to = part.To;
            for (int j = i + step; j >= 0 && j < map.Items.Length; j += step)
            {
                var other = map.Items[j];
                if (!other.Stable || other.Bpm is not double adjacent || !TuneSections.SameTempo(tempo, adjacent)) break;
                double phase = (other.FirstBeat - part.FirstBeat) * tempo / 60;
                if (Math.Abs(phase - Math.Round(phase)) > 0.15) break;
                from = Math.Min(from, other.From);
                to = Math.Max(to, other.To);
                if (from <= low && to >= high) break;
            }
            double origin = part.FirstBeat;
            if (clip.Bpm is double global && TuneSections.SameTempo(tempo, global))
            {
                // Keep bar numbering and the more precise long observation
                // when the local grid confirms the original beat.
                double phase = (origin - clip.FirstBeat) * global / 60;
                if (Math.Abs(phase - Math.Round(phase)) < 0.08 && Math.Abs(tempo / global - 1) < 0.002)
                    (tempo, origin) = (global, clip.FirstBeat);
            }
            return part with { From = Math.Max(low, from), To = Math.Min(high, to), Bpm = tempo, FirstBeat = origin };
        }
        return null;
    }

    /// <summary>Suggest the start of the overlap on each source, in arranged seconds.
    /// A cue takes priority. A measured intro or outro must not discard a large
    /// part of a tune, nor move the edit into an adjacent transition.</summary>
    public static (double? MixOut, double? MixIn) SuggestPoints(Clip old, Clip next, int bars, bool cut = false) =>
        SuggestPoints(old, next, bars, cut, Edge(old, false), Edge(next, true));

    private static (double? MixOut, double? MixIn) SuggestPoints(Clip old, Clip next, int bars, bool cut,
        TuneSection? tail, TuneSection? head)
    {
        double end = OwnOut(old), begin = next.FadeIn?.WasIn ?? next.In;
        double low = Math.Max(old.In, old.FadeIn?.Tempo?.To ?? old.FadeIn?.To ?? 0);
        double high = Math.Min(next.Out, next.FadeOut?.Tempo?.From ?? next.FadeOut?.From ?? next.Out);
        double period = 240 / (tail?.Bpm ?? old.Bpm ?? 120);
        double span = cut ? 0 : bars * period;
        while (span > period && (span > (end - low) / 2 || span > (high - begin) / 2)) span /= 2;
        double? leave = old.TransitionCue(false, low, end - span + Near, (low + end) / 2);
        double? enter = next.TransitionCue(true, begin, high, (begin + high) / 2);
        if (leave is null && end - low > span)
        {
            double at = end;
            if (old.Loop is null && old.Analysis is { } known)
            {
                double measured = known.RhythmEnd ?? known.Exit;
                if (measured >= end - 0.15 * (end - low) && measured <= end && measured - span > low)
                    at = measured;
            }
            if (tail is not null)
            {
                at = Math.Clamp(at, tail.From + span <= tail.To ? tail.From + span : tail.To, tail.To);
                double aligned = tail.FirstBeat + Math.Floor((at - span + Near - tail.FirstBeat) / period) * period;
                if (aligned >= tail.From - Near)
                    leave = cut ? aligned : BeatPhrase.Prefer(aligned, tail, bars, false, Math.Max(tail.From, (low + end) / 2), at);
            }
            leave ??= old.Bpm is null ? at - span : Beats.Lines(old, low, at - span + Near)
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
            if (head?.Bpm is double tempo)
            {
                double bar = 240 / tempo;
                at = Math.Max(head.From, at < head.To ? at : begin);
                double aligned = head.FirstBeat + Math.Ceiling((at - Near - head.FirstBeat) / bar) * bar;
                if (aligned >= begin && aligned < head.To)
                    enter = cut ? aligned : BeatPhrase.Prefer(aligned, head, bars, true, Math.Max(begin, head.From), head.To);
            }
            enter ??= next.Bpm is null ? at : Beats.Lines(next, Math.Max(begin, at - 0.05), high)
                .Where(b => b.Number % BeatsPerBar == 0).Select(b => (double?)b.At).FirstOrDefault();
        }
        return (leave, enter);
    }

    private static bool Uncertain(Clip clip, TuneSection? edge) => !clip.GridByHand && edge is null
        && (clip.Analysis is { Confidence: < 0.60 } || clip.Loop is null && clip.Analysis?.Sections is not null);

    private static string? Smart(Clip old, Clip next, BlendOptions project)
    {
        var tail = Edge(old, false);
        var head = Edge(next, true);
        // Blend draws ordinary curves. Supply the two local grids only to
        // that calculation and never overwrite either clip's base tempo.
        var saved = (old.Bpm, old.FirstBeat, next.Bpm, next.FirstBeat);
        try
        {
            List<DjMix.Match> offers = [];
            if (project.DjMix && DjMix.FindPhrases(old, next, project, offers) is { } match)
            {
                (old.Bpm, next.Bpm) = (match.OutBpm, match.InBpm);
                (old.FirstBeat, next.FirstBeat) = (old.Analysis!.FirstBeat, next.Analysis!.FirstBeat);
                var choice = new TransitionSettings(match.Bars, TransitionShape.Mixer, TransitionTempo.Match,
                    project.SwapBass, match.Leave, match.Enter);
                next.Transition = choice;
                string? result;
                try { result = Audition(old, next, project, match, offers) ?? Draw(old, next, project, automatic: true); }
                finally { next.Transition = null; }
                if (result != null)
                {
                    if (next.FadeIn is { Timed: null, Automatic: null } fade) next.FadeIn = fade with { Automatic = choice };
                    return $"Auto · DJ · {result}";
                }
                (old.Bpm, old.FirstBeat, next.Bpm, next.FirstBeat) = saved;
            }
            if (tail is not null) (old.Bpm, old.FirstBeat) = (tail.Bpm, tail.FirstBeat);
            if (head is not null) (next.Bpm, next.FirstBeat) = (head.Bpm, head.FirstBeat);
            // Some PAL drivers use 32 frames per pulse, others 24. Three
            // of the slow beats then span exactly four fast ones. Count that
            // common phrase on the fast grid without changing playback speed.
            if (project.DjMix && old.Bpm is double a && next.Bpm is double b
                && old.GridAnchors is not { Length: > 0 } && next.GridAnchors is not { Length: > 0 }
                && !Uncertain(old, tail) && !Uncertain(next, head)
                && Math.Abs(Math.Max(a, b) / Math.Min(a, b) * 0.75 - 1) < 0.002)
            {
                if (a < b)
                {
                    old.Bpm = a * 4 / 3;
                    if (tail is not null) tail = tail with { Bpm = old.Bpm };
                }
                else
                {
                    next.Bpm = b * 4 / 3;
                    if (head is not null) head = head with { Bpm = next.Bpm };
                }
            }
            return Smart(old, next, project, tail, head);
        }
        finally { (old.Bpm, old.FirstBeat, next.Bpm, next.FirstBeat) = saved; }
    }

    private static string? Smart(Clip old, Clip next, BlendOptions project, TuneSection? tail, TuneSection? head)
    {
        double gap = old.Bpm is double a && next.Bpm is double b
            ? Math.Abs(Math.Log2(Beats.Fold(a / b))) : 0;
        var cap = old.TempoLimits(project.MaxTempoPercent);
        var other = next.TempoLimits(project.MaxTempoPercent);
        double ratioOfTempos = Beats.Fold((old.Bpm ?? 120) / (next.Bpm ?? 120));
        FadeCause? free = old.Bpm is null || next.Bpm is null ? FadeCause.MissingBeat
            : Uncertain(old, tail) || Uncertain(next, head) ? FadeCause.UncertainBeat
            : ratioOfTempos * (1 - cap.Down) > 1 + other.Up + Near || 1 - other.Down > ratioOfTempos * (1 + cap.Up) + Near ? FadeCause.TempoLimit
            : (double.IsInfinity(cap.Up) && double.IsInfinity(cap.Down) || double.IsInfinity(other.Up) && double.IsInfinity(other.Down)) && gap > 0.24 ? FadeCause.LargeGap : null;

        bool clash = old.Key is not null && next.Key is not null && !MusicKey.Fits(MusicKey.OfClip(old), MusicKey.OfClip(next));
        double room = Math.Min(old.Out - old.In, next.Out - next.In) / 2;
        double bar = 240 / Math.Min(old.Bpm ?? 120, next.Bpm ?? 120);
        bool cramped = room < bar * 4;
        // The global bar setting is a ceiling. A wide gap, short intro or
        // harmonic clash calls for Quick. Very close pairs can use Long Mix.
        int wanted = free.HasValue || cramped || clash || gap > 0.14 ? 2 : gap < 0.04 && room >= 16 * bar ? 16 : 8;
        // A drum loop also works under a new key. Reserve the full phrase when the grids agree.
        if (project.DjMix && free is null) wanted = project.Bars;
        int bars = Math.Min(wanted, project.Bars);
        if (tail is not null) room = Math.Min(room, tail.To - tail.From);
        if (head is not null) room = Math.Min(room, head.To - head.From);
        while (bars > 1 && bars * bar > room) bars /= 2;
        if (room < bar && (head is not null || tail is not null)) free ??= FadeCause.UncertainBeat;
        TransitionShape shape = wanted == 2 ? TransitionShape.Linear
            : project.SwapBass && gap > 0.05 ? TransitionShape.Mixer : TransitionShape.Smooth;
        var (leave, enter) = SuggestPoints(old, next, bars, false, tail, head);
        // A bar boundary or an explicit cue can reduce the usable length
        // further. Check the actual start on each side before matching.
        static bool Fits(TuneSection? part, double? at, double span) =>
            part is null || at is double start && start >= part.From - Near && start + span <= part.To + Near;
        if (free is null && (tail is not null || head is not null))
        {
            double ratio = old.Bpm!.Value / next.Bpm!.Value;
            double leaving = 240 / old.Bpm.Value, entering = leaving * Beats.Fold(ratio);
            while (!Fits(tail, leave, bars * leaving) || !Fits(head, enter, bars * entering))
            {
                if (bars <= 1) { free = FadeCause.UncertainBeat; break; }
                bars /= 2;
                (leave, enter) = SuggestPoints(old, next, bars, false, tail, head);
            }
        }
        if (free.HasValue)
        {
            // A short fade should use the measured tail instead of cutting the
            // last two bars to a fraction of their intended length.
            if (!old.TransitionCue(false, old.In, old.Out, (old.In + old.Out) / 2).HasValue) leave = null;
        }
        var settings = new TransitionSettings(bars, shape, free.HasValue ? TransitionTempo.Keep : TransitionTempo.Match,
            project.DjMix && free is null ? project.SwapBass : shape == TransitionShape.Mixer, leave, enter);
        var options = project with { Bars = bars, SwapBass = settings.SwapBass, SmartTransitions = false };
        try
        {
            // The automatic choice is metadata on the generated fade. It must
            // never turn this into a hand-edited transition on Update mix.
            next.Transition = settings;
            string? done = free.HasValue ? ByTime(old, next, options, free.Value) : Draw(old, next, options, automatic: true);
            if (done is null && (free.HasValue || tail is null && head is null))
            {
                next.Transition = settings = settings with { MixIn = null, MixOut = null };
                done = free.HasValue ? ByTime(old, next, options, free.Value) : Draw(old, next, options, automatic: true);
            }
            if (done is null && !free.HasValue)
            {
                next.Transition = settings = new TransitionSettings(1, TransitionShape.Linear, TransitionTempo.Keep, false);
                done = ByTime(old, next, options with { Bars = 1, SwapBass = false },
                    tail is null && head is null ? FadeCause.ByChoice : FadeCause.UncertainBeat);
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
