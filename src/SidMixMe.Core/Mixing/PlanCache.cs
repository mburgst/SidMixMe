using SidMixMe.Sid;

namespace SidMixMe.Mixing;

public static partial class Blend
{
    /// <summary>One planner's private collection of completed fades. Only Draw is
    /// memoized. Median speed, lanes, absolute positions, overall levelling and
    /// reconciliation with the edited timeline always run on fresh clips.</summary>
    internal sealed class PlanCache
    {
        private const int Capacity = 2048;
        private readonly Dictionary<(string, string), List<Entry>> _pairs = [];
        private int _variants = 1;

        internal int Hits { get; private set; }

        internal void Prepare(IReadOnlyList<Clip> setlist)
        {
            // Keep several phrase lengths during the target-duration search.
            // Discard pairs which are no longer adjacent on the next estimate.
            _variants = Math.Clamp(Capacity / Math.Max(1, setlist.Count), 1, 16);
            if (_pairs.Count == 0) return;
            var live = new HashSet<(string, string)>();
            for (int i = 1; i < setlist.Count; i++)
                live.Add((setlist[i - 1].Id, setlist[i].Id));
            foreach (var (pair, list) in _pairs)
            {
                if (!live.Contains(pair)) _pairs.Remove(pair);
                else if (list.Count > _variants) list.RemoveRange(_variants, list.Count - _variants);
            }
        }

        // Draw reads source-local positions, the incoming fade boundary and
        // prepared curves. It never uses the lane or generated instance ID.
        private readonly record struct State(double In, double Out, double Length, double Speed,
            double? Bpm, double FirstBeat, bool GridByHand, string? Key, double Semitones,
            bool KeepPitch, bool ProtectTempo, int? Limit, TempoBounds? Bounds, TuneLoop? Loop, int Tracks,
            double? FadeEnd, double? GlideEnd, TuneAnalysis? Analysis, VoiceMap? RoleMap)
        {
            internal static State Of(Clip c) => new(c.In, c.Out, c.Length, c.Speed, c.Bpm, c.FirstBeat,
                c.GridByHand, c.Key, c.Semitones, c.KeepPitch, c.ProtectTempo, c.TempoLimit, c.Directional, c.Loop,
                c.Tracks.Count, c.FadeIn?.To, c.FadeIn?.Tempo?.To, c.Analysis, c.RoleMap);
        }

        private sealed class Input(Clip c)
        {
            private readonly State _state = Snapshot(c);
            private readonly BeatAnchor[] _anchors = c.GridAnchors?.ToArray() ?? [];
            private readonly HotCue[] _hot = c.HotCues?.ToArray() ?? [];
            private readonly double[] _cues = [.. c.Cues];
            private readonly CurvePoint[] _volume = [.. c.Volume.Points];
            private readonly CurvePoint[] _bass = [.. c.Bass.Curve.Points];
            private readonly CurvePoint[] _tempo = [.. c.Tempo.Points];

            private static State Snapshot(Clip clip)
            {
                var state = State.Of(clip);
                return state.Analysis is { Sections: { } map } scan
                    ? state with { Analysis = scan with { Sections = new([.. map.Items]) } } : state;
            }

            internal bool Matches(Clip clip) => _state == State.Of(clip)
                && _anchors.AsSpan().SequenceEqual(clip.GridAnchors)
                && _hot.AsSpan().SequenceEqual(clip.HotCues)
                && clip.Cues.SequenceEqual(_cues)
                && clip.Volume.Points.SequenceEqual(_volume)
                && clip.Bass.Curve.Points.SequenceEqual(_bass)
                && clip.Tempo.Points.SequenceEqual(_tempo);
        }

        private sealed class Output(Clip clip, BlendMark mark)
        {
            private readonly Curve _volume = clip.Volume.Copy(), _bass = clip.Bass.Curve.Copy(), _tempo = clip.Tempo.Copy();
            private readonly BlendMark _mark = Copy(mark);

            private static BlendMark Copy(BlendMark fade) => fade.Tempo is { } glide
                ? fade with { Tempo = glide with { Was = [.. glide.Was] } } : fade;

            internal BlendMark Restore(Clip target)
            {
                target.Volume = _volume.Copy();
                target.Bass.Curve = _bass.Copy();
                target.Tempo = _tempo.Copy();
                return Copy(_mark);
            }
        }

        private sealed record Entry(BlendOptions Options, Input Left, Input Right, Output Exit, Output EntryFade,
            double Out, double In)
        {
            internal void Apply(Clip old, Clip next)
            {
                old.FadeOut = Exit.Restore(old);
                next.FadeIn = EntryFade.Restore(next);
                SetOut(old, Out);
                double wasIn = next.In;
                next.In = In;
                // Use exactly the same order of floating point operations as
                // Draw. A shortened prefix can bring a pickup before time zero.
                Place(old, next, old.FadeOut.From, next.FadeIn.From);
                if (next.In != In) next.FadeIn = next.FadeIn with { WasIn = wasIn };
            }
        }

        internal bool Apply(Clip old, Clip next, BlendOptions options)
        {
            // DJ edits depend on individual voice controls and write loops and track envelopes.
            if (old.HasHighlights || next.HasHighlights || options.DjMix || next.Transition is not null || options.KeepCurves || old.SourceId is null || next.SourceId is null)
                return Draw(old, next, options) is not null;
            var pair = (old.SourceId, next.SourceId);
            if (!_pairs.TryGetValue(pair, out var variants))
            {
                if (_pairs.Count >= Capacity) return Draw(old, next, options) is not null;
                _pairs[pair] = variants = [];
            }
            for (int i = 0; i < variants.Count; i++)
            {
                Entry hit = variants[i];
                if (hit.Options != options || !hit.Left.Matches(old) || !hit.Right.Matches(next)) continue;
                hit.Apply(old, next);
                Hits++;
                return true;
            }

            var left = new Input(old);
            var right = new Input(next);
            if (Draw(old, next, options) is null) return false;
            // Do not store a clipped pickup or a hard cut with different placement.
            if (next.Start > 0 && old.FadeOut is { } a && a.To > a.From && next.FadeIn is { } b)
            {
                if (variants.Count >= _variants) variants.RemoveAt(variants.Count - 1);
                variants.Insert(0, new(options, left, right, new(old, a), new(next, b), old.Out, next.In));
            }
            return true;
        }
    }
}
