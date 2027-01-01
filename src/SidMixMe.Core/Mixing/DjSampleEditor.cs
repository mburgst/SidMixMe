using SidMixMe.Audio;

namespace SidMixMe.Mixing;

internal static partial class DjMix
{
    internal sealed record SampleChoice(Clip Source, int Voice, VoiceRole Role, double From, double Period,
        double Duration, double BeatOffset, int HostVoice, Func<Clip> Build);

    internal static (int Voice, double Length, int Plays) SampleInfo(Clip sample)
    {
        int track = sample.Tracks.FindIndex(t => !t.Mute && t.Loop != null);
        if (track < 0 || sample.Tracks[track].Loop is not { } loop || loop.To <= loop.From) return default;
        double period = loop.To - loop.From;
        return (Voice(track), period, (int)Math.Round((loop.Until - loop.From) / period));
    }

    // Reuse the automatic planner's tone, voice, beat-ratio and protection checks.
    // Only the chosen alternative is turned into a clip, and only on a private preview plan or Apply.
    internal static SampleChoice[] Alternatives(Mix mix, Clip sample, BlendOptions options,
        Clip? donor, int voice, double bars, int plays)
    {
        if (sample.Sample is not { } link || sample.Locked || sample.LockTransition ||
            bars is not (0.5 or 0.75 or 1 or 1.5 or 2) || plays is < 2 or > 8 || voice is < 0 or > 9 ||
            mix.Decks.FirstOrDefault(c => c.Id == link.HostId) is not { } host ||
            Blend.Protected(mix).Contains(host)) return [];
        var time = new TimeMap(host.Speed, host.Tempo);
        double heard = time.ToHeard(host.In) + sample.Start - host.Start;
        double from = time.ToArranged(heard);
        if (from + 1e-6 < Math.Max(host.In, host.FadeIn?.Tempo?.To ?? host.FadeIn?.To ?? host.In) ||
            SamplePhrases(host).FirstOrDefault(p => p.Part.From <= from + 1e-6 && from < p.Part.To - 1e-6) is not { } phrase)
            return [];
        double until = from + phrase.Bar * bars * plays;
        double duration = time.ToHeard(until) - heard;
        double limit = Math.Min(phrase.Part.To, Math.Min(host.Out, host.FadeOut?.Tempo?.From ?? host.FadeOut?.From ?? host.Out));
        foreach (var other in mix.Clips)
        {
            if (other == sample || other == host) continue;
            if (other.Start >= sample.Start)
                limit = Math.Min(limit, time.ToArranged(heard + other.Start - sample.Start));
            else if (MixPlan.EndOf(other) > sample.Start + 1e-6) return [];
        }
        var slot = new Slot(phrase, from, until, sample.Start, duration, plays, 0);
        var original = SampleInfo(sample);
        // Bound memory when the timeline contains hundreds of measured sections.
        const int cap = 128;
        var candidates = new PriorityQueue<Insert, (double Score, int Order)>();
        int order = 0;
        foreach (var deck in mix.Decks)
        {
            if (donor != null && deck != donor || deck.Song == host.Song &&
                (deck.File == host.File || deck.Md5 != null && deck.Md5 == host.Md5)) continue;
            foreach (var source in SamplePhrases(deck))
            {
                var v = source.Voices;
                foreach (int number in new[] { v.Drums, v.Bass, v.Arpeggio }.Distinct())
                {
                    if (number == 0 || voice > 0 && voice != number) continue;
                    var pick = Choose(slot, source, VoiceRole.Drums, options.MaxTempoPercent, bars, number);
                    if (pick == null || pick.Space.Until > limit + 1e-6 || host.CoversHighlight(from, pick.Space.Until) ||
                        Math.Abs(time.TempoAt(from) - time.TempoAt(pick.Space.Until)) > 0.001 ||
                        host.Tempo.Points.Any(p => p.At > from && p.At < pick.Space.Until)) continue;
                    // Sample several downbeats in this phrase, even in a two-tune project.
                    double last = Math.Min(source.Part.To - pick.Period, deck.Length - plays * pick.Period);
                    int steps = (int)Math.Floor((last - pick.From) / source.Bar + 1e-8);
                    for (int i = 0; i <= Math.Min(4, steps); ++i)
                    {
                        double at = pick.From + (steps > 4 ? i * steps / 4 : i) * source.Bar;
                        if (sample.File == deck.File && sample.Song == deck.Song && original.Voice == number &&
                            Math.Abs(at - sample.In) < 1e-6 && Math.Abs(original.Length - pick.Period) < 1e-6 &&
                            original.Plays == plays) continue;
                        double fit = SampleFit(pick with { From = at }, Signature(deck, at, number));
                        if (!double.IsFinite(fit)) continue;
                        var rank = (pick.Score + fit - i * 0.1, -order++);
                        if (candidates.Count == cap)
                        {
                            candidates.TryPeek(out _, out var minimum);
                            if (minimum.CompareTo(rank) >= 0) continue;
                            candidates.Dequeue();
                        }
                        candidates.Enqueue(pick with { From = at }, rank);
                    }
                }
            }
        }
        double phase = Math.IEEERemainder(from - phrase.Beat, phrase.Bar / 4);
        SampleChoice Choice(Insert candidate)
        {
            Clip Make()
            {
                var replacement = MakeSample(candidate, sample.Id);
                replacement.BuiltStart = null;
                replacement.BuiltStamp = null;
                replacement.Lane = sample.Lane;
                replacement.Mute = sample.Mute;
                replacement.Solo = sample.Solo;
                replacement.Gain = sample.Gain;
                return replacement;
            }
            return new(candidate.Source.Clip, candidate.Voice, candidate.Role, candidate.From, candidate.Period,
                candidate.Space.Duration, phase, candidate.HostVoice, Make);
        }
        return [.. candidates.UnorderedItems.OrderByDescending(c => c.Priority).Select(c => Choice(c.Element))
            .DistinctBy(c => (c.Source.File, c.Source.Song, c.Voice, c.From))];
    }
}
