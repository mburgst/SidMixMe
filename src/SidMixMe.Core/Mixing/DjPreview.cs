using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

public static partial class Blend
{
    // Draw on copies. Only the winning pair gets committed, so rejected takes
    // cannot leave tempo points, loops or EQ on the timeline.
    private static string? Audition(Clip old, Clip next, BlendOptions project, DjMix.Match match)
    {
        var variants = DjMix.Ranked(old, next, project, match).Take(4).ToArray();
        if (variants.Length == 0) return null;
        var left = project.Preview?.Audio(old);
        var right = project.Preview?.Audio(next);
        int heard = 0;
        double best = double.NegativeInfinity;
        (Clip A, Clip B, DjTrial Trial, string Result)? winner = null;
        foreach (var trial in variants)
        {
            project.Cancel.ThrowIfCancellationRequested();
            Clip a = old.Copy(), b = next.Copy();
            string? result = Draw(a, b, project with { Trial = trial }, automatic: true);
            if (!trial.Applied || result == null) continue;
            double score = trial.Score;
            if (trial.Tempo == DjTempo.Glide)
                score -= Math.Min(0.5, 2 * Math.Abs(Math.Log2(Beats.Fold(match.OutBpm / match.InBpm))));
            // For a wide half/double-time transition, prefer keeping the
            // outgoing pulse and recovering afterwards over rushing the exit.
            else if (match.OutBpm / match.InBpm is > 1.41 or < 0.71 &&
                Math.Abs(Math.Log2(Beats.Fold(match.OutBpm / match.InBpm))) > 0.20)
                score += trial.Tempo switch { DjTempo.After => 0.42, DjTempo.Before => -0.25, _ => 0 };
            if (left != null && right != null)
            {
                try
                {
                    score -= project.Preview!.Rate(a, b, left, right, trial.Swap, match.Bars, project.Cancel);
                    heard++;
                }
                catch (Exception ex) when (DjPreview.Recoverable(ex))
                {
                    // A failed read during an audition cannot be compared to
                    // completed stereo scores. Rank this pair from scratch.
                    var fallback = Audition(old, next, project with { Preview = null }, match);
                    if (fallback != null && next.FadeIn is { Dj: { } choice } fade)
                        next.FadeIn = fade with { Dj = choice with { MissingAudio = true } };
                    return fallback;
                }
            }
            if (score > best) (best, winner) = (score, (a, b, trial, result));
        }
        if (winner is not { } take) return null;
        var plan = take.Trial;
        take.B.FadeIn = take.B.FadeIn! with
        {
            Dj = new(plan.Style, plan.Tempo.ToString(), project.SwapBass ? plan.Swap : null, heard)
            {
                PreviousStyle = old.FadeIn?.Dj?.Style,
                MissingAudio = project.Preview?.Failed(old) == true || project.Preview?.Failed(next) == true,
                Guided = project.Style == plan.Style || project.Route?.GetValueOrDefault(next.Id) == plan.Style
            }
        };
        Restore(old, take.A);
        Restore(next, take.B);
        return $"{plan.Style} · {take.Result}";
    }
}

internal sealed class DjPreview
{
    // Keep mappings local to one planning run. No PCM or file handles are
    // retained by the editable project, undo history or analysis cache.
    private readonly Dictionary<string, StemSet> _sources = [];
    private readonly Dictionary<string, string> _hashes = [];
    private readonly HashSet<string> _missing = [];
    private DjAuditionCache _cache = new();
    private RenderBudget _budget = RenderPool.Default;
    internal int Hits => _cache.Hits;
    internal int Failures => _missing.Count;
    internal bool Failed(Clip clip) => _missing.Contains(clip.SourceId ?? clip.Id) ||
        _sources.ContainsKey(clip.SourceId ?? clip.Id) && Audio(clip) == null;

    internal static bool Recoverable(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException ||
        ex is InvalidOperationException { InnerException: { } inner } && Recoverable(inner);

    internal static async Task<DjPreview> Prepare(StemService stems, IEnumerable<Clip> tunes,
        Action<double>? progress, CancellationToken cancel)
    {
        var result = new DjPreview { _cache = DjAuditionCache.For(stems), _budget = stems.Budget };
        Clip[] clips = [.. tunes.Where(c => c.Analysis?.Patterns is { MeasuredBeats: true } && c.Loop == null)
            .Select(c => new Clip { Id = c.Id, File = c.File, Md5 = c.Md5, Song = c.Song, Length = c.Length,
                Out = c.Length, Semitones = c.Semitones, Sound = c.Sound })];
        if (clips.Length == 0) return result;
        int completed = 0;
        // A missing file must not discard the other 99 successful readings.
        // Split only failed batches, sharing already completed stem work.
        async Task Read(Clip[] batch)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                Dictionary<string, string>? verified = null;
                var sounds = await stems.FinalSounds(batch, null, cancel, hashes => verified = hashes).ConfigureAwait(false);
                for (int i = 0; i < batch.Length; i++)
                {
                    var c = batch[i];
                    string hash = verified![c.File];
                    if (sounds[i].Sound is not { IsLive: false } sound ||
                        c.Md5 != null && !string.Equals(c.Md5, hash, StringComparison.OrdinalIgnoreCase))
                    {
                        result._missing.Add(c.Id);
                        continue;
                    }
                    result._sources[c.Id] = sound;
                    result._hashes[c.Id] = hash;
                }
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                cancel.ThrowIfCancellationRequested();
                if (batch.Length > 1)
                {
                    int split = batch.Length / 2;
                    await Read(batch[..split]).ConfigureAwait(false);
                    await Read(batch[split..]).ConfigureAwait(false);
                    return;
                }
                result._missing.Add(batch[0].Id);
            }
            completed += batch.Length;
            progress?.Invoke((double)completed / clips.Length);
        }
        foreach (var group in clips.Chunk(32)) await Read(group).ConfigureAwait(false);
        return result;
    }

    internal StemSet? Audio(Clip c) => _sources.TryGetValue(c.SourceId ?? c.Id, out var sound)
        && sound.Seconds >= c.Out - 0.01 ? sound : null;


    internal double Rate(Clip a, Clip b, StemSet left, StemSet right, double swap, int bars, CancellationToken cancel)
    {
        string key = DjAuditionCache.Key(a, b, _hashes[a.SourceId ?? a.Id], _hashes[b.SourceId ?? b.Id], swap, bars);
        return _cache.Measure(key, () => Penalty(a, b, left, right, swap, bars, cancel, _budget), cancel);
    }

    // Listen to the first loop join, the bass change and the exit. Use the
    // ordinary preview path with its per-voice arrangement, EQ and limiter.
    internal static double Penalty(Clip a, Clip b, StemSet left, StemSet right, double swap, int bars,
        CancellationToken cancel, RenderBudget? budget = null)
    {
        var plan = MixPlan.Create(new Mix { Clips = [a, b] }, c => new(ReferenceEquals(c, a) ? left : right, false, true, 1, null));
        var time = new TimeMap(a.Speed, a.Tempo);
        double Heard(double at) => a.Start + time.ToHeard(at) - time.ToHeard(a.In);
        double start = a.FadeOut!.From, span = a.Out - start;
        double beat = (Heard(a.Out) - Heard(start)) / (4 * bars);
        const int rate = LoudnessMeter.Rate;
        var samples = new float[rate * 4];
        double sum = 0;
        int n = 0;
        var joins = a.Tracks.Where(t => t.Loop is { Dj: true }).Select(t => t.Loop!.To)
            .Append(start + span * swap).Append(a.Out).Distinct().ToArray();
        // One join at a time on the existing low-priority render pool.
        RenderPool.Run(1, budget ?? RenderPool.Default, cancel, _ =>
        {
            cancel.ThrowIfCancellationRequested();
            long frame = (long)Math.Round(Math.Max(0, Heard(joins[n]) - 1) * rate);
            new MixRenderer(rate).Render(plan, frame, samples);
            sum += Analyse(samples, beat);
            return ++n < joins.Length;
        }, analysis: true);
        return sum / n;
    }

    // Stereo blocks of 25 ms. Discard filter warm-up after each seek. Penalize
    // low-end holes relative to the surrounding groove and pairs of kick attacks
    // too close to form a subdivision. Use relative levels across different SIDs.
    internal static double Analyse(ReadOnlySpan<float> pcm, double beat)
    {
        const int rate = LoudnessMeter.Rate, size = rate / 40;
        int n = pcm.Length / (size * 2);
        if (n < 12) return 0;
        var level = new double[n];
        var bass = new double[n];
        double low = 0, smooth = 0, previous = 0, peak = 0;
        double alpha = 1 - Math.Exp(-2 * Math.PI * 155 / rate);
        for (int k = 0; k < n; k++)
        {
            for (int i = 0; i < size; i++)
            {
                int p = (k * size + i) * 2;
                double x = (pcm[p] + pcm[p + 1]) / 2;
                low += alpha * (x - low);
                smooth += alpha * (low - smooth);
                level[k] += x * x;
                bass[k] += smooth * smooth;
                if (Math.Abs(k - n / 2) <= 1) peak = Math.Max(peak, Math.Abs(x - previous));
                previous = x;
            }
            level[k] = Math.Sqrt(level[k] / size);
            bass[k] = Math.Sqrt(bass[k] / size);
        }
        double mean = level.Skip(4).Average(), bed = bass.Skip(4).Average();
        if (mean < 0.0001) return 3;
        double cost = 0;
        int last = -100, run = 0;
        for (int k = 5; k < n; k++)
        {
            if (bass[k] < bed * 0.22 && bed > mean * 0.08)
            {
                if (++run >= 5) cost += 0.06;
            }
            else run = 0;
            if (bass[k] > 1.65 * bed && bass[k] > bass[k - 1] * 1.75)
            {
                if (k - last >= 2 && k - last < Math.Min(6, beat * 9)) cost += 0.24;
                last = k;
            }
            if (k > 7 && Math.Abs(level[k] - level[k - 3]) > mean * 1.25) cost += 0.05;
        }
        double before = level.Skip(4).Take(n / 2 - 4).Average();
        double after = level.Skip(n / 2).Average();
        cost += 0.84 * Math.Abs(before - after) / mean;
        cost += Math.Clamp(peak / mean - 6, 0, 6) * 0.12;
        int lag = (int)Math.Round(beat * 40);
        if (lag > 1 && lag < n / 2)
        {
            double difference = 0;
            for (int k = lag + 4; k < n; k++) difference += Math.Abs(level[k] - level[k - lag]);
            if (difference < mean * (n - lag - 4) * 0.055) cost += 0.18;
        }
        return cost;
    }
}
