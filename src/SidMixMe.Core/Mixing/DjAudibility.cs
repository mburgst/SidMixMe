using SidMixMe.Audio;

namespace SidMixMe.Mixing;

// Measure the isolated oscillators as well as the final stereo bus. The
// register analysis cannot tell a nearly silent part from a loud lead.
internal static class DjAudibility
{
    internal readonly record struct Bands(double Low, double Body, double Lead, double Top)
    {
        internal double Power => Low + Body + Lead + Top;

        internal static Bands Sum(Bands a, Bands b) =>
            new(a.Low + b.Low, a.Body + b.Body, a.Lead + b.Lead, a.Top + b.Top);

        // Weight interference in each band by its share of the guide.
        internal double MaskedBy(Bands other)
        {
            static double Lost(double a, double b) => a * b / (a + b + 1e-12);
            return (Lost(Low, other.Low) + Lost(Body, other.Body) + Lost(Lead, other.Lead) +
                Lost(Top, other.Top)) / (Power + 1e-12);
        }
    }

    // Three crossover estimates, with a second low-pass stage to separate
    // a drum's low fundamental from the buzz on a combined SID oscillator.
    internal static Bands Measure(ReadOnlySpan<short> samples, double rate, double gain, double bass)
    {
        if (samples.Length < 8 || gain <= 0) return default;
        double Alpha(int hz) => 1 - Math.Exp(-2 * Math.PI * hz / rate);
        double a = Alpha(180), b = Alpha(650), c = Alpha(2900);
        double low = 0, bottom = 0, mid = 0, high = 0;
        double p = 0, q = 0, r = 0, s = 0;
        foreach (short sample in samples)
        {
            double x = sample / 32768.0;
            low += a * (x - low);
            bottom += a * (low - bottom);
            mid += b * (x - mid);
            high += c * (x - high);
            p += bottom * bottom;
            q += (mid - low) * (mid - low);
            r += (high - mid) * (high - mid);
            s += (x - high) * (x - high);
        }
        double scale = gain * gain / samples.Length;
        return new(p * scale * bass * bass, q * scale, r * scale, s * scale);
    }

    private static void Read(Clip clip, StemSet source, BlendMark mark, int guide, Bands[] backing,
        Bands[]? melody, CancellationToken cancel, int only = -1)
    {
        double rate = source.SamplesPerSecond;
        int window = (int)Math.Round(rate * 0.045);
        for (int v = 0; v < Math.Min(clip.Tracks.Count, source.TrackCount); v++)
        {
            if (only >= 0 && v != only) continue;
            var track = clip.Tracks[v];
            if (track.Mute || track.Gain <= 0 || v % Clip.TracksPerChip == 3) continue;
            cancel.ThrowIfCancellationRequested();
            using var read = source.ReadTrack(v);
            var pcm = read.Samples;
            var target = melody != null && v - v / Clip.TracksPerChip + 1 == guide ? melody : backing;
            for (int i = 0; i < target.Length; i++)
            {
                double at = mark.From + (mark.To - mark.From) * (i + 0.25) / target.Length;
                double level = track.Volume.At(at) * track.Gain * clip.Gain * clip.LevelFactor * clip.Volume.At(at);
                if (clip.LevelCuts != null) level *= clip.CutFactor(v, at);
                if (level < 0.01) continue;
                double position = at;
                if (track.Loop is { } loop && at >= loop.To && at < loop.Until && loop.To > loop.From)
                    position = loop.From + (at - loop.From) % (loop.To - loop.From);
                int start = (int)Math.Round(position * rate);
                if ((uint)start >= pcm.Length) continue;
                var band = Measure(pcm.Slice(start, Math.Min(window, pcm.Length - start)), rate, level, clip.Bass.At(at));
                target[i] = Bands.Sum(target[i], band);
            }
        }
    }

    // Adjust only the new low-level answers. Compare their actual power in
    // the guide's dominant bands before caching or rendering the finalist.
    internal static void Balance(Clip a, Clip b, StemSet left, StemSet right, int bars,
        DjTrial trial, DjPartLocks? locks, CancellationToken cancel)
    {
        if (trial.Backing == null || a.FadeOut is not { } mark || b.FadeIn == null) return;
        int n = 8 * bars;
        var lead = new Bands[n];
        Read(b, right, b.FadeIn, trial.Guide, new Bands[n], lead, cancel);
        foreach (var group in trial.Backing.GroupBy(x => x.Track))
        {
            if (locks?.Voice(false, group.Key) == true) continue;
            var voice = new Bands[n];
            Read(a, left, mark, 0, voice, null, cancel, group.Key);
            var points = a.Tracks[group.Key].Volume.Points;
            foreach (var part in group)
            {
                int first = Math.Max(0, (int)Math.Round(part.From * n));
                int end = Math.Min(n, (int)Math.Round(part.To * n));
                for (int k = 0; k < points.Count; k++)
                {
                    var p = points[k];
                    double at = (p.At - mark.From) / (mark.To - mark.From);
                    if (p.Dj != DjSide.Exit || p.Value <= 0 || at < part.From - 1e-6 || at >= part.To) continue;
                    int i = Math.Clamp((int)(at * n), first, end - 1);
                    double loss = lead[i].MaskedBy(voice[i]);
                    double scale = lead[i].Power < 1e-9 ? 1.35 : Math.Clamp(1.15 - loss * 1.30, 0.42, 1.1);
                    points[k] = p with { Value = Math.Min(0.52, p.Value * scale) };
                }
            }
        }
    }

    internal static double Cost(Clip a, Clip b, StemSet left, StemSet right, int bars, int guide,
        CancellationToken cancel)
    {
        if (guide <= 0 || bars < 1 || a.FadeOut == null || b.FadeIn == null) return 0;
        int count = 8 * bars;
        var old = new Bands[count];
        var support = new Bands[count];
        var lead = new Bands[count];
        Read(a, left, a.FadeOut, 0, old, null, cancel);
        Read(b, right, b.FadeIn, guide, support, lead, cancel);
        double interference = 0, finish = 0, joint = 0;
        int lines = 0, distinct = 0, opening = 0, middle = 0, peak = 0;
        for (int i = 0; i < count; i++)
        {
            double incoming = support[i].Power + lead[i].Power;
            double total = old[i].Power + incoming;
            if (total < 1e-9) continue;
            double share = incoming / total;
            if (share is > 0.10 and < 0.90) joint++;
            if (i < count / 4 && lead[i].Power > total * 0.05) opening++;
            if (i >= count / 4 && i < 3 * count / 4 && share is > 0.09 and < 0.91) middle++;
            if (i >= count / 3 && i < 7 * count / 8 && share > 0.50 && lead[i].Power > total * 0.15) peak++;
            if (i >= count - 8) finish += Math.Max(0, 0.80 - share) / 8;
            if (lead[i].Power < 1e-9) continue;
            double masked = lead[i].MaskedBy(Bands.Sum(old[i], support[i]));
            interference += Math.Max(0, masked - 0.45);
            if (masked < 0.6) distinct++;
            lines++;
        }
        double cost = lines == 0 ? 0.40 : 1.55 * interference / lines;
        if (distinct < count / 10) cost += 0.22;
        if (joint < count * 0.15) cost += 0.20;
        if (bars >= 8)
        {
            cost += 0.24 * Math.Max(0, 1 - opening * 12.0 / count);
            cost += 0.34 * Math.Max(0, 1 - middle * 5.0 / count);
            if (peak < count / 16) cost += 0.17;
        }
        return cost + finish;
    }
}
