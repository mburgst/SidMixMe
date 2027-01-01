using SidMixMe.Audio;
using SidMixMe.Sid;

namespace SidMixMe.Mixing;

public static partial class Blend
{
    private sealed record Take(Clip A, Clip B, DjMix.Match Section, DjTrial Trial, string Result);

    // Keep distinct musical choices in the final round. Tiny changes of the
    // same cue must not crowd out a different phrase or a shorter overlap.
    internal static IEnumerable<DjMix.Match> Sections(DjMix.Match first, List<DjMix.Match> offers)
    {
        yield return first;
        var ranked = offers.OrderByDescending(c => c.Merit).ToArray();
        if (ranked.FirstOrDefault(c => c.Bars == first.Bars &&
            Math.Abs(c.Enter - first.Enter) * c.InBpm >= 479) is { } entry) yield return entry;
        if (ranked.FirstOrDefault(c => c.Bars == first.Bars &&
            Math.Abs(c.Leave - first.Leave) * c.OutBpm >= 479 &&
            Math.Abs(c.Enter - first.Enter) * c.InBpm < 479) is { } exit) yield return exit;
        if (ranked.FirstOrDefault(c => c.Bars != first.Bars) is { } shorter) yield return shorter;
    }

    private static IEnumerable<DjMix.Match> Passages(DjMix.Match first, List<DjMix.Match> offers)
    {
        var ranked = offers.OrderByDescending(c => c.Merit).ToArray();
        foreach (var m in Sections(first, offers)) yield return m;
        if (ranked.FirstOrDefault(c => c.InBpm != first.InBpm || c.OutBpm != first.OutBpm) is { } pulse)
            yield return pulse;
        if (ranked.FirstOrDefault(c => c.Landmark is >= 0.15 and <= 0.50 &&
            Math.Abs(c.Enter - first.Enter) * c.InBpm > 959) is { } hook) yield return hook;
        if (ranked.FirstOrDefault(c => (first.Leave - c.Leave) * c.OutBpm > 1919) is { } early)
            yield return early;
    }

    private static IEnumerable<Take> Arrangements(Clip old, Clip next, BlendOptions project,
        DjMix.Match first, List<DjMix.Match> offers)
    {
        foreach (var section in Passages(first, offers).Distinct())
        {
            double ratio = section.OutBpm / section.InBpm;
            double gap = Math.Abs(Math.Log2(Beats.Fold(ratio)));
            bool wide = ratio is > 1.41 or < 0.71 && gap > 0.20;
            var styles = DjMix.Ranked(old, next, project, section).Take(4).ToArray();
            foreach (var style in styles)
            foreach (var texture in Enum.GetValues<DjTexture>())
            {
                // Expand the best style on each passage, including a different
                // lead assignment. Bound the other styles to the open version.
                if (style != styles[0] && texture != DjTexture.Open) continue;
                foreach (var tempo in Enum.GetValues<DjTempo>())
                {
                    project.Cancel.ThrowIfCancellationRequested();
                    if (tempo != DjTempo.Glide && gap < 0.002) continue;
                    Clip a = old.Copy(), b = next.Copy();
                    (a.Bpm, b.Bpm) = (section.OutBpm, section.InBpm);
                    b.Transition = next.Transition! with { Bars = section.Bars, MixOut = section.Leave, MixIn = section.Enter };
                    var trial = new DjTrial(style.Style, tempo, style.Score)
                        { Texture = texture, Landmark = section.Landmark };
                    string? result = Draw(a, b, project with { Trial = trial }, automatic: true);
                    if (!trial.Applied || result == null || trial.Tempo != tempo ||
                        texture == DjTexture.Drop && trial.BreakBeats == 0) continue;
                    trial.Score += 0.40 * (section.Merit - first.Merit);
                    trial.Score += tempo switch
                    {
                        DjTempo.Glide => -Math.Min(0.5, 2 * gap),
                        DjTempo.After when wide => 0.48,
                        DjTempo.Before when wide => -0.25,
                        DjTempo.Shared => gap * 0.5,
                        _ => 0
                    };
                    yield return new(a, b, section, trial, result);
                }
            }
        }
    }

    private static IEnumerable<Take> Finalists(Take[] ranked)
    {
        if (ranked.Length == 0) yield break;
        var best = ranked[0];
        yield return best;
        var used = new HashSet<Take> { best };
        // One slot per musical contrast, then the best remaining passages.
        foreach (var take in new[]
        {
            ranked.FirstOrDefault(t => t.Section != best.Section),
            ranked.FirstOrDefault(t => (t.Trial.BreakBeats > 0) != (best.Trial.BreakBeats > 0)),
            ranked.FirstOrDefault(t => t.Section.InBpm != best.Section.InBpm || t.Section.OutBpm != best.Section.OutBpm),
            ranked.FirstOrDefault(t => t.Trial.Guide != best.Trial.Guide),
            ranked.FirstOrDefault(t => t.Section.Bars != best.Section.Bars),
            ranked.FirstOrDefault(t => t.Section == best.Section && t.Trial.Tempo != best.Trial.Tempo),
            ranked.FirstOrDefault(t => t.Trial.Texture == DjTexture.Layered)
        })
            if (take != null && used.Add(take)) yield return take;
        var sections = used.Select(t => t.Section).ToHashSet();
        foreach (var take in ranked)
            if (sections.Add(take.Section) && used.Add(take)) yield return take;
        foreach (var take in ranked)
            if (used.Add(take)) yield return take;
    }

    // Draw on copies. Only the winning pair gets committed, so rejected takes
    // cannot leave tempo points, loops or EQ on the timeline.
    private static string? Audition(Clip old, Clip next, BlendOptions project, DjMix.Match match,
        List<DjMix.Match> offers)
    {
        var review = project.Review;
        if (review?.Target != next.Id) review = null;
        if (review?.Selected is { } known)
        {
            Restore(old, known.Left);
            Restore(next, known.Right);
            return known.Result;
        }
        var ranked = Arrangements(old, next, project, match, offers).OrderByDescending(t => t.Trial.Score).ToArray();
        var left = project.Preview?.Audio(old);
        var right = project.Preview?.Audio(next);
        int heard = 0;
        var sections = new HashSet<DjMix.Match>();
        List<(Take Take, double Score, double? Cost)> scores = [];
        // A different style or guide search can draw the exact same curves.
        // Spend the audio budget once per distinct pair of decks.
        var finalists = Finalists(ranked).DistinctBy(t =>
            DjAuditionCache.Key(t.A, t.B, "A", "B", t.Trial.Swap, t.Section.Bars));
        foreach (var candidate in finalists.Take(project.Bars >= 12 ? 8 : 5))
        {
            project.Cancel.ThrowIfCancellationRequested();
            double score = candidate.Trial.Score;
            double? cost = null;
            if (left != null && right != null)
            {
                try
                {
                    cost = project.Preview!.Rate(candidate.A, candidate.B, left, right, candidate.Trial.Swap,
                        candidate.Section.Bars, project.Cancel, candidate.Trial.BreakBeats);
                    score -= cost.Value;
                    heard++;
                    sections.Add(candidate.Section);
                }
                catch (Exception ex) when (DjPreview.Recoverable(ex))
                {
                    // Incomplete audio scores are not comparable with pattern scores.
                    if (review != null) review.AudioFailed = true;
                    var fallback = Audition(old, next, project with { Preview = null }, match, offers);
                    if (fallback != null && next.FadeIn is { Dj: { } choice } fade)
                        next.FadeIn = fade with { Dj = choice with { MissingAudio = true } };
                    return fallback;
                }
            }
            scores.Add((candidate, score, cost));
        }
        if (scores.Count == 0) return null;
        // Keep the real finalists only in the open editor. All other callers
        // retain the best pair, with the original first-wins tie break.
        foreach (var (take, score, cost) in scores.OrderByDescending(s => s.Score))
        {
            var plan = take.Trial;
            take.B.FadeIn = take.B.FadeIn! with
            {
                Automatic = take.B.Transition,
                Dj = new(plan.Style, plan.Tempo.ToString(), project.SwapBass ? plan.Swap : null, heard)
                {
                    Sections = sections.Count, Guide = plan.Guide, BreakBeats = plan.BreakBeats,
                    PreviousStyle = old.FadeIn?.Dj?.Style,
                    MissingAudio = review?.AudioFailed == true || project.Preview?.Failed(old) == true || project.Preview?.Failed(next) == true,
                    Guided = project.Style == plan.Style || project.Route?.GetValueOrDefault(next.Id) == plan.Style
                }
            };
            string result = $"{plan.Style} · {take.Result}";
            if (review != null)
                review.Ranked.Add(new(take.A, take.B, score, cost, result, plan.OutBassTrack, plan.InBassTrack));
            else
            {
                Restore(old, take.A);
                Restore(next, take.B);
                return result;
            }
        }
        var first = review!.Ranked[0];
        Restore(old, first.Left);
        Restore(next, first.Right);
        return first.Result;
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


    internal double Rate(Clip a, Clip b, StemSet left, StemSet right, double swap, int bars,
        CancellationToken cancel, int breakBeats = 0)
    {
        string key = DjAuditionCache.Key(a, b, _hashes[a.SourceId ?? a.Id], _hashes[b.SourceId ?? b.Id], swap, bars);
        return _cache.Measure(key + "/" + breakBeats,
            () => Penalty(a, b, left, right, swap, bars, cancel, _budget, breakBeats), cancel);
    }

    // One uninterrupted pass. Carry limiter, EQ, resampler and meter state
    // across worker yields. Keep only the 25 ms envelopes for longer phrases.
    internal static double Penalty(Clip a, Clip b, StemSet left, StemSet right, double swap, int bars,
        CancellationToken cancel, RenderBudget? budget = null, int breakBeats = 0)
    {
        var plan = MixPlan.Create(new Mix { Clips = [a, b] }, c => new(ReferenceEquals(c, a) ? left : right, false, true, 1, null));
        var time = new TimeMap(a.Speed, a.Tempo);
        double Heard(double at) => a.Start + time.ToHeard(at) - time.ToHeard(a.In);
        double start = a.FadeOut!.From, end = Heard(a.Out);
        double beat = (end - Heard(start)) / (4 * bars);
        double first = Math.Max(a.Start, Heard(start) - 2 * beat);
        double last = Math.Min(MixPlan.EndOf(b), end + 8 * beat);
        const int rate = LoudnessMeter.Rate;
        var samples = new float[rate];
        var renderer = new MixRenderer(rate);
        var meter = new Meter();
        long frame = (long)Math.Round(first * rate), stop = (long)Math.Round(last * rate);
        RenderPool.Run(1, budget ?? RenderPool.Default, cancel, _ =>
        {
            cancel.ThrowIfCancellationRequested();
            int frames = (int)Math.Min(stop - frame, samples.Length / 2);
            var buffer = samples.AsSpan(0, frames * 2);
            renderer.Render(plan, frame, buffer);
            meter.Add(buffer);
            frame += frames;
            return frame < stop;
        }, analysis: true);
        return meter.Score(beat, breakBeats, Heard(start + (a.Out - start) * swap) - first, end - first);
    }

    internal static double Analyse(ReadOnlySpan<float> pcm, double beat, int breakBeats = 0, double? swap = null)
    {
        var meter = new Meter();
        meter.Add(pcm);
        return meter.Score(beat, breakBeats, swap is double at ? [at] : []);
    }

    private sealed class Meter
    {
        private const int Size = LoudnessMeter.Rate / 40;
        private static readonly double Alpha = 1 - Math.Exp(-2 * Math.PI * 155 / LoudnessMeter.Rate);
        private readonly List<double> _level = [], _bass = [];
        private int _frames;
        private double _power, _bottom, _low, _smooth, _previous, _peak;

        internal void Add(ReadOnlySpan<float> pcm)
        {
            for (int p = 0; p < pcm.Length; p += 2)
            {
                double l = pcm[p], r = pcm[p + 1], x = (l + r) / 2;
                _low += Alpha * (x - _low);
                _smooth += Alpha * (_low - _smooth);
                _power += (l * l + r * r) / 2;
                _bottom += _smooth * _smooth;
                if (_level.Count >= 4) _peak = Math.Max(_peak, Math.Abs(x - _previous));
                _previous = x;
                if (++_frames < Size) continue;
                _level.Add(Math.Sqrt(_power / Size));
                _bass.Add(Math.Sqrt(_bottom / Size));
                _power = _bottom = _frames = 0;
            }
        }

        internal double Score(double beat, int breakBeats, params double[] joins)
        {
            int n = _level.Count;
            if (n < 12) return 0;
            double mean = _level.Skip(4).Average(), bed = _bass.Skip(4).Average();
            if (mean < 0.0001) return 3;
            int last = -100, run = 0, longest = 0;
            double cost = 0;
            for (int k = 5; k < n; k++)
            {
                if (_bass[k] < bed * 0.22 && bed > mean * 0.08)
                {
                    if (++run >= 5) cost += 0.06;
                    longest = Math.Max(longest, run);
                }
                else run = 0;
                if (_bass[k] > 1.65 * bed && _bass[k] > _bass[k - 1] * 1.75)
                {
                    if (k - last >= 2 && k - last < Math.Min(6, beat * 9)) cost += 0.24;
                    last = k;
                }
                if (k > 7 && Math.Abs(_level[k] - _level[k - 3]) > mean * 1.25) cost += 0.05;
            }
            // Normalise event counts by duration. Still catch a single bad
            // bar, even if the remaining fifteen sound perfectly even.
            int pulse = Math.Max(2, (int)Math.Round(beat * 40));
            cost *= 80.0 / n;
            cost += 0.13 * Math.Clamp((double)longest / pulse - 0.5, 0, 4);
            cost += Math.Clamp(_peak / mean - 6, 0, 6) * 0.12;
            int width = Math.Min(4 * pulse, (n - 4) / 2);
            double Jump(int at)
            {
                int w = Math.Min(width, Math.Min(at - 4, n - at));
                if (w < 4) return 0;
                double level = 0, bass = 0;
                for (int i = at - w; i < at; i++)
                {
                    level += _level[i] - _level[i + w];
                    bass += _bass[i] - _bass[i + w];
                }
                return (Math.Abs(level) / mean + 0.48 * Math.Abs(bass) / Math.Max(bed, mean * 0.08)) / w;
            }
            // Reward a deliberate drop only if the low pulse continues and
            // the returning beat restores energy. Never excuse a missing beat.
            int change = joins.Length > 0 ? (int)Math.Round(joins[0] * 40) : 0;
            int widthOfBreak = pulse * breakBeats;
            bool drop = widthOfBreak > 0 && change > widthOfBreak && change + pulse <= n
                && bed > mean * 0.08 && Enumerable.Range(1, breakBeats).All(i =>
                    _bass.Skip(change - i * pulse).Take(pulse).Average() > bed * 0.40)
                && _level.Skip(change).Take(pulse).Average() >
                    1.10 * _level.Skip(change - widthOfBreak).Take(widthOfBreak).Average();
            double worst = 0;
            for (int k = 4 + width; k <= n - width; k += pulse)
                worst = Math.Max(worst, Jump(k));
            cost += 0.52 * worst;
            foreach (double join in joins)
            {
                int at = (int)Math.Round(join * 40);
                cost += (drop && at == change ? 0.15 : 0.55) * Jump(at);
            }
            if (drop) cost -= Math.Min(cost, 0.14);
            if (change >= width && change + width < n && bed > mean * 0.08)
            {
                double oldLow = _bass.Skip(change - width).Take(width).Average();
                double newLow = _bass.Skip(change).Take(width).Average();
                cost += 0.70 * Math.Max(0, 0.72 * oldLow - newLow) / bed;
            }
            if (pulse < n / 2)
            {
                double difference = 0;
                for (int k = pulse + 4; k < n; k++) difference += Math.Abs(_level[k] - _level[k - pulse]);
                if (difference < mean * (n - pulse - 4) * 0.055) cost += 0.18;
            }
            return cost;
        }
    }
}
