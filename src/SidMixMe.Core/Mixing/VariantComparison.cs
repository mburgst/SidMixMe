namespace SidMixMe.Mixing;

/// <summary>A portable transition recipe. Resolve it again on apply, since a previous
/// operation in the dialog may have moved or replaced either neighbour.</summary>
internal sealed record VariantEdge(string From, string To, string Label, TransitionSettings Recipe, bool Changed)
{
    public override string ToString() => (Changed ? "• " : "") + Label;

    internal string? Apply(Mix target)
    {
        Clip? a = target.Clips.Find(c => c.Id == From), b = target.Clips.Find(c => c.Id == To);
        if (a is null || b is null) return null;
        var options = target.Options?.Blend ?? new BlendOptions();
        return Blend.Edit(target, a, b, Recipe, options with { Tempo = MixTempo.Kept });
    }
}

internal sealed record VariantComparison(int Added, int Removed, int Moved, int TempoChanges,
    int DifferentEdges, VariantEdge[] Choices, string[] Details, int AutomationChanges,
    int VoiceChanges, int EffectChanges, int Ambiguous, int SampleChanges)
{
    private static string FileKey(Clip clip) => OperatingSystem.IsWindows() ? clip.File.ToUpperInvariant() : clip.File;

    private static bool SameTune(Clip a, Clip b) => a.Song == b.Song &&
        (a.Md5 is { Length: > 0 } && b.Md5 is { Length: > 0 }
            ? a.Md5.Equals(b.Md5, StringComparison.OrdinalIgnoreCase) : FileKey(a) == FileKey(b));

    // Complete a pass for ALL occurrences before trying any weaker identity.
    // An inserted copy at the beginning must not steal a later exact ID.
    internal static (int[] Positions, bool[] Uncertain, bool[] Used) Match(Clip[] before, Clip[] after)
    {
        int[] positions = Enumerable.Repeat(-1, after.Length).ToArray();
        bool[] used = new bool[before.Length], uncertain = new bool[after.Length];
        void Pass(Func<Clip, string?> key, bool allowCopies)
        {
            var left = Enumerable.Range(0, before.Length).Where(i => !used[i] && key(before[i]) is { Length: > 0 })
                .ToLookup(i => (key(before[i]), before[i].Song));
            var right = Enumerable.Range(0, after.Length).Where(i => positions[i] < 0 && key(after[i]) is { Length: > 0 })
                .GroupBy(i => (key(after[i]), after[i].Song));
            foreach (var group in right)
            {
                var old = left[group.Key];
                bool ambiguous = old.Count() > 1 || group.Count() > 1;
                if (ambiguous && !allowCopies) continue;
                foreach (var (index, i) in old.Zip(group))
                {
                    if (!SameTune(before[index], after[i])) continue;
                    positions[i] = index;
                    used[index] = true;
                    uncertain[i] = ambiguous;
                }
            }
        }
        Pass(c => c.Id, false);
        Pass(c => c.SourceId, false);
        Pass(c => c.Md5?.ToUpperInvariant(), true);
        Pass(FileKey, true);
        return (positions, uncertain, used);
    }

    // Longest increasing subsequence of surviving IDs. Inserting a tune
    // shifts positions but does not count as moving every following tune.
    private static bool[] StableOrder(int[] positions)
    {
        int[] tails = new int[positions.Length], previous = new int[positions.Length];
        int length = 0;
        for (int i = 0; i < positions.Length; i++)
        {
            if (positions[i] < 0) continue;
            int lo = 0, hi = length;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (positions[tails[mid]] < positions[i]) lo = mid + 1;
                else hi = mid;
            }
            previous[i] = lo == 0 ? -1 : tails[lo - 1];
            tails[lo] = i;
            if (lo == length) length++;
        }
        bool[] stable = new bool[positions.Length];
        if (length > 0)
            for (int i = tails[length - 1]; i >= 0; i = previous[i]) stable[i] = true;
        return stable;
    }

    private static bool SameRoles(VoiceMap? a, VoiceMap? b) => ReferenceEquals(a, b) ||
        a != null && b != null && a.Solo == b.Solo && a.Mute == b.Mute && a.Regions.SequenceEqual(b.Regions);

    private static bool SamePatterns(PatternTake[]? a, PatternTake[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if ((a?.Length ?? 0) != (b?.Length ?? 0)) return false;
        if (a == null || b == null) return true;
        for (int i = 0; i < a.Length; i++)
        {
            PatternTake left = a[i], right = b[i];
            if (left.Name != right.Name || left.From != right.From || left.To != right.To ||
                left.Enabled != right.Enabled || left.Changes.Length != right.Changes.Length) return false;
            for (int n = 0; n < left.Changes.Length; n++)
            {
                PatternChange x = left.Changes[n], y = right.Changes[n];
                if (x.Lane != y.Lane || x.Track != y.Track || x.Was != y.Was || x.Now != y.Now ||
                    !x.Before.SequenceEqual(y.Before) || !x.After.SequenceEqual(y.After)) return false;
            }
        }
        return true;
    }

    private static bool SameFade(BlendMark? a, BlendMark? b) => ReferenceEquals(a, b) ||
        a != null && b != null && a.From == b.From && a.To == b.To && a.Timed == b.Timed &&
        a.Echo == b.Echo && a.Voice == b.Voice && a.KeepBass == b.KeepBass && a.Automatic == b.Automatic &&
        a.Tempo?.From == b.Tempo?.From && a.Tempo?.To == b.Tempo?.To;


    private static TransitionSettings Recipe(Clip a, Clip b, AutoMixOptions? defaults) =>
        b.Transition ?? b.FadeIn?.Automatic ?? new(b.FadeIn?.Timed?.Bars ?? defaults?.Bars ?? 8,
            TransitionShape.Mixer, b.FadeIn?.Timed is null ? TransitionTempo.Match : TransitionTempo.Keep,
            b.FadeIn is { } mark ? !mark.KeepBass : defaults?.SwapBass ?? true, a.FadeOut?.From, b.FadeIn?.From);

    internal static VariantComparison Between(Mix current, Mix variant)
    {
        var before = current.Decks.OrderBy(c => c.Start).ToArray();
        var after = variant.Decks.OrderBy(c => c.Start).ToArray();
        var (positions, uncertain, used) = Match(before, after);
        bool[] stable = StableOrder(positions);
        var frozen = Blend.Protected(current);
        static string Tempo(Clip c)
        {
            if (c.Bpm is null) return $"{c.Speed * 100:0.#}%";
            var map = new TimeMap(c.Speed, c.Tempo);
            double At(double at) => (Beats.Tempo(c, at) ?? c.Bpm.Value) * map.TempoAt(at);
            return c.Tempo.IsEmpty ? $"{At(c.In):0.#} BPM" : $"{At(c.In):0.#}…{At(c.Out):0.#} BPM";
        }
        List<string> details = [];
        List<VariantEdge> choices = [];
        int moved = 0, tempos = 0, sameEdges = 0, automation = 0, voices = 0, effects = 0, samples = 0;
        if (current.Gain != variant.Gain) details.Add($"Master gain   ·   {current.Gain:0.###} → {variant.Gain:0.###}");
        bool Compare(Clip old, Clip clip, string label)
        {
            int count = details.Count;
            void Note(string what) => details.Add($"{label}  ·  {what}");
            bool tempoCurve = !old.Tempo.Points.SequenceEqual(clip.Tempo.Points);
            bool grid = old.FirstBeat != clip.FirstBeat || !(old.GridAnchors ?? []).SequenceEqual(clip.GridAnchors ?? []);
            if (old.Speed != clip.Speed || old.Bpm != clip.Bpm || tempoCurve || grid)
            {
                tempos++;
                Note($"{Tempo(old)} → {Tempo(clip)}" + (grid ? " · beat grid" : "") + (tempoCurve ? " · tempo curve" : ""));
            }
            if (!(old.MustPlay ?? []).SequenceEqual(clip.MustPlay ?? [])) Note("must-play sections");
            if (old.Locked != clip.Locked || old.LockTransition != clip.LockTransition) Note("edit locks");
            if (old.In != clip.In || old.Out != clip.Out || old.Loop != clip.Loop || old.Lane != clip.Lane)
                Note("trim, loop or lane");
            if (old.Gain != clip.Gain || old.Mute != clip.Mute || old.Solo != clip.Solo || old.LevelDb != clip.LevelDb)
                Note("gain, mute or solo");
            bool eqCurve = !old.Bass.Curve.Points.SequenceEqual(clip.Bass.Curve.Points) ||
                !old.Mid.Curve.Points.SequenceEqual(clip.Mid.Curve.Points) ||
                !old.Treble.Curve.Points.SequenceEqual(clip.Treble.Curve.Points);
            bool filterCurve = !old.FilterCurve.Points.SequenceEqual(clip.FilterCurve.Points);
            bool eq = old.Bass.Gain != clip.Bass.Gain || old.Mid.Gain != clip.Mid.Gain || old.Treble.Gain != clip.Treble.Gain || eqCurve;
            bool filter = old.Filter != clip.Filter || filterCurve;
            bool volume = !old.Volume.Points.SequenceEqual(clip.Volume.Points);
            bool pattern = !SamePatterns(old.PatternTakes, clip.PatternTakes);
            bool trackCurves = false;
            List<string> changed = [];
            if (old.Tracks.Count != clip.Tracks.Count) changed.Add("track count");
            if (!SameRoles(old.RoleMap, clip.RoleMap)) changed.Add("roles");
            for (int t = 0; t < Math.Min(old.Tracks.Count, clip.Tracks.Count); t++)
            {
                var a = old.Tracks[t];
                var b = clip.Tracks[t];
                bool curve = !a.Volume.Points.SequenceEqual(b.Volume.Points);
                trackCurves |= curve;
                if (curve || a.Gain != b.Gain || a.Mute != b.Mute || a.Solo != b.Solo || a.Loop != b.Loop)
                    changed.Add($"SID {t / 4 + 1} {(t % 4 == 3 ? "samples" : $"V{t % 4 + 1}")}");
            }
            if (old.FadeIn?.Voice != clip.FadeIn?.Voice || old.FadeOut?.Voice != clip.FadeOut?.Voice)
                changed.Add("voice fade");
            if (changed.Count > 0)
            {
                voices++;
                Note($"voices · {string.Join(", ", changed)}");
            }
            if (volume || trackCurves || pattern || tempoCurve || filterCurve || eqCurve)
            {
                automation++;
                Note("automation" + (volume ? " · volume" : "") + (trackCurves ? " · voices" : "") +
                    (pattern ? " · patterns" : "") + (eqCurve ? " · EQ" : "") + (filterCurve ? " · filter" : "") +
                    (tempoCurve ? " · tempo" : ""));
            }
            bool pitch = old.KeepPitch != clip.KeepPitch || old.Semitones != clip.Semitones || old.Tuning != clip.Tuning;
            bool echo = (old.FadeIn?.Echo ?? false) != (clip.FadeIn?.Echo ?? false) ||
                (old.FadeOut?.Echo ?? false) != (clip.FadeOut?.Echo ?? false);
            bool sound = (old.Sound ?? ChipSound.Default) != (clip.Sound ?? ChipSound.Default);
            if (eq || filter || pitch || echo || sound)
            {
                effects++;
                Note("effects" + (eq ? " · EQ" : "") + (filter ? " · filter" : "") +
                    (pitch ? " · pitch" : "") + (echo ? " · echo" : "") + (sound ? " · SID sound" : ""));
            }
            return count != details.Count;
        }
        var hosts = new Dictionary<string, string>();
        for (int i = 0; i < after.Length; i++)
        {
            Clip incoming = after[i];
            int pos = positions[i];
            string label = $"{i + 1}  {incoming.Title}  ·  song {incoming.Song}";
            if (pos < 0) { details.Add($"+  {label}"); continue; }
            Clip match = before[pos];
            hosts[incoming.Id] = match.Id;
            if (uncertain[i]) details.Add($"{label}  ·  duplicate paired by order · transfer disabled");
            if (!stable[i])
            {
                moved++;
                details.Add($"{label}  ·  position {pos + 1} → {i + 1}");
            }
            Compare(match, incoming, label);
            if (i == 0 || pos == 0 || positions[i - 1] != pos - 1) continue;
            Clip previous = before[pos - 1], outgoing = after[i - 1];
            var recipe = Recipe(outgoing, incoming, variant.Options);
            bool changed = recipe != Recipe(previous, match, current.Options) ||
                !SameFade(outgoing.FadeOut, previous.FadeOut) || !SameFade(incoming.FadeIn, match.FadeIn) ||
                Math.Abs((incoming.Start - outgoing.Start) - (match.Start - previous.Start)) > 1e-6;
            if (!changed) sameEdges++;
            else details.Add($"{i}  {outgoing.Title} → {incoming.Title}  ·  transition changed");
            if (!uncertain[i - 1] && !uncertain[i] && !frozen.Contains(previous) && !frozen.Contains(match) &&
                (incoming.Transition != null || incoming.FadeIn != null && outgoing.FadeOut != null))
                choices.Add(new(previous.Id, match.Id, $"{i}  {outgoing.Title} → {incoming.Title} · {recipe.Shape} · {recipe.Bars} bars", recipe, changed));
        }
        for (int i = 0; i < before.Length; i++)
            if (!used[i]) details.Add($"−  {i + 1}  {before[i].Title}  ·  song {before[i].Song}");

        // Generated inserts keep a host link. They never split a deck pair.
        Clip[] Inserts(Mix m) => [.. m.Clips.Where(c => c.Sample != null).OrderBy(c => c.Start)];
        Clip[] oldSamples = Inserts(current), newSamples = Inserts(variant);
        var (links, _, seen) = Match(oldSamples, newSamples);
        for (int i = 0; i < newSamples.Length; i++)
        {
            Clip sample = newSamples[i];
            string label = $"DJ sample {i + 1}  ·  {sample.Title}";
            if (links[i] < 0) { details.Add("+  " + label); samples++; continue; }
            Clip old = oldSamples[links[i]];
            bool different = Compare(old, sample, label);
            DjSample link = sample.Sample!;
            if (old.Start != sample.Start || old.Sample != (link with { HostId = hosts.GetValueOrDefault(link.HostId) ?? "" }))
            {
                details.Add($"{label}  ·  placement, host or voice exchange");
                different = true;
            }
            if (different) samples++;
        }
        for (int i = 0; i < oldSamples.Length; i++)
            if (!seen[i]) { details.Add($"−  DJ sample  ·  {oldSamples[i].Title}"); samples++; }
        int matched = used.Count(v => v);
        return new(after.Length - matched, before.Length - matched, moved, tempos,
            Math.Max(0, Math.Max(before.Length, after.Length) - 1 - sameEdges), [.. choices], [.. details],
            automation, voices, effects, uncertain.Count(v => v), samples);
    }
}
