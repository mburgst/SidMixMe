using SidMixMe.Mixing;

namespace SidMixMe.Audio;

internal sealed partial class ExportReuse
{
    // Prefix keys include signal order, ducking routes, EQ, source identities
    // and limiter lookahead. As soon as one key differs, later keys diverge
    // too. Seek the last compatible block, never an approximate cue time.
    internal static long SharePrefix(ExportReuse[] copies, MixPlan[] plans, long until,
        Action<double>? progress, CancellationToken token)
    {
        if (copies.Length < 2 || copies.Any(c => c._ordinals.Count != c._ids.Length)) return 0;
        var origin = copies[0];
        const int block = ExportWindow.Block;
        long lo = 0, hi = until / block;
        while (lo < hi)
        {
            long mid = (lo + hi + 1) / 2;
            string key = origin.PointKey(mid * block);
            if (copies.All(c => c.PointKey(mid * block) == key)) lo = mid;
            else hi = mid - 1;
        }
        long split = lo * block;
        if (split == 0) return 0;
        // A sparse take may already start *after* the common part. Only
        // render from a take which still has the required voices in memory.
        int source = Array.FindIndex(copies, c => c.PinnedFrame < split);
        if (source < 0) return split;
        origin = copies[source];
        var renderer = new MixRenderer(Player.SampleRate);
        long begin = origin.Resume(split, ref renderer);
        var buffer = new float[block * 2];
        long nextYield = 0;
        for (long at = begin; at < split; at += block)
        {
            token.ThrowIfCancellationRequested();
            origin.Budget.YieldForPlayback(token, ref nextYield);
            // Save only completed blocks, at the same bounded interval as
            // exports. A cancelled comparison can reuse them after restart.
            origin.Remember(at, split, renderer);
            renderer.Render(plans[source], at, buffer);
            renderer.TakeMinimumGain();
            if ((at - begin) % (32 * block) == 0)
                progress?.Invoke((double)(at - begin) / (split - begin));
        }
        // Retain a private copy for sparse takes even if the bounded cache
        // is cleared between preparation, measurement and listening.
        origin.Remember(split, split, renderer);
        string identity = origin.PointKey(split);
        if (MixerPointCache.Encode(renderer, identity, origin._ordinals) is { } data)
            foreach (var copy in copies)
                if (copy.PinnedFrame < split && copy.PointKey(split) == identity)
                    copy._anchor = (split, data);
        return split;
    }
}

public static partial class MixExport
{
    internal sealed record Passage(Mix Mix, MixRange Range);

    // The chosen entry can play with a short lead-in while the exact
    // comparisons are running. Do not mix this preview into meter readings,
    // the export, or reusable checkpoints. Include echo tails and ducking.
    internal static Task<Player.PreviewSlice> ListenEarly(Passage passage, StemService stems,
        CancellationToken token) => Task.Run(async () =>
    {
        var mix = passage.Mix;
        var window = ExportWindow.Of(AutoMix.Duration(mix.Clips), passage.Range);
        if (window.End - window.Start > Player.SampleRate * 12L)
            throw new ArgumentOutOfRangeException(nameof(passage));
        const int block = ExportWindow.Block;
        long from = Math.Max(0, window.Start - Player.SampleRate) / block * block;
        bool solo = mix.Clips.Any(c => c.Solo);
        var nearby = Required(mix, passage.Range).Where(c => !c.Mute && (!solo || c.Solo)).ToArray();
        var audible = nearby.Where(c => MixPlan.LastFrameExclusive(c) > from).ToHashSet();
        var hosts = audible.Where(c => c.Sample == null).Select(c => c.Id).ToHashSet();
        Clip[] needed = [.. nearby.Where(c => audible.Contains(c) || Ducks(c, hosts))];
        var sounds = await stems.FinalSounds(needed, null, token).ConfigureAwait(false);
        int next = 0;
        var plan = MixPlan.Create(mix, c => next < needed.Length && c == needed[next]
            ? sounds[next++] : new ClipSound(null, true, true, 1, null));
        var renderer = new MixRenderer(Player.SampleRate);
        var buffer = new float[block * 2];
        var pcm = new float[2 * (int)(window.End - window.Start)];
        for (long at = from; at < window.End; at += block)
        {
            token.ThrowIfCancellationRequested();
            var span = window.Read(plan, renderer, buffer, at);
            if (!span.IsEmpty) span.CopyTo(pcm.AsSpan((int)Math.Max(0, at - window.Start) * 2));
        }
        token.ThrowIfCancellationRequested();
        return new Player.PreviewSlice(new(window.Start, window.End), plan, null, null, Captured: pcm);
    }, token);

    internal static Task<MixInspection[]> InspectTogether(IReadOnlyList<Passage> variants, StemService stems,
        Action<string, double>? progress, CancellationToken token,
        Action<int, MixInspection>? ready = null, int selected = 0) => Task.Run(async () =>
    {
        if (variants.Count == 0) return Array.Empty<MixInspection>();
        if ((uint)selected >= variants.Count) throw new ArgumentOutOfRangeException(nameof(selected));
        var clips = variants.Select(t => Required(t.Mix, t.Range)).ToArray();
        var keys = new ExportReuse[variants.Count];
        Dictionary<string, string> sources = [];
        bool[]? Identify(string?[] arrangements)
        {
            var selectedVoices = new bool[arrangements.Length];
            int offset = 0;
            for (int i = 0; i < clips.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var mix = variants[i].Mix;
                bool solo = mix.Clips.Any(c => c.Solo);
                keys[i] = new ExportReuse(stems, mix.Gain,
                    [.. clips[i].Index().Where(p => !p.Item.Mute && (!solo || p.Item.Solo))
                        .Select(p => (p.Item, arrangements[offset + p.Index]))], sources);
                // Verify all inputs and the exact signal history, including
                // earlier audio. Only the PCM requests can be skipped.
                var window = ExportWindow.Of(AutoMix.Duration(mix.Clips), variants[i].Range);
                long start = keys[i].Pin(window.Start);
                SelectAfter(clips[i], solo, start, selectedVoices.AsSpan(offset, clips[i].Length));
                offset += clips[i].Length;
            }
            return selectedVoices;
        }
        // One verification per distinct SID, one render per distinct
        // arrangement, including when several drafts use the same file.
        var sounds = await stems.FinalSounds([.. clips.SelectMany(c => c)],
            done => progress?.Invoke("Preparing shared voices", 0.30 * done), token,
            current => sources = current, Identify).ConfigureAwait(false);
        var plans = new MixPlan[variants.Count];
        int sound = 0;
        long before = long.MaxValue;
        for (int i = 0; i < plans.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            int next = 0;
            var required = clips[i];
            plans[i] = MixPlan.Create(variants[i].Mix, c => next < required.Length && required[next] == c
                ? sounds[sound + next++] : new ClipSound(null, true, true, 1, null));
            sound += required.Length;
            before = Math.Min(before, ExportWindow.Of(plans[i].Length, variants[i].Range).Start);
        }
        ExportReuse.SharePrefix(keys, plans, before, p => progress?.Invoke("Preparing common audio", 0.30 + 0.30 * p), token);
        var results = new MixInspection[variants.Count];
        // Deliver the selected draft first, then the current take and the
        // remaining alternatives. Keep result indexes stable for A/B switching.
        for (int step = 0; step < results.Length; step++)
        {
            int i = step == 0 ? selected : step <= selected ? step - 1 : step;
            token.ThrowIfCancellationRequested();
            var report = keys[i].Measure(plans[i], variants[i].Range,
                p => progress?.Invoke($"Checking mix {step + 1} of {results.Length}", 0.60 + 0.40 * (step + p) / results.Length), token);
            token.ThrowIfCancellationRequested();
            results[i] = new(plans[i], report, keys[i]);
            ready?.Invoke(i, results[i]);
            token.ThrowIfCancellationRequested();
        }
        return results;
    }, token);
}
